using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Contracts.V1;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public sealed record DispatchCapitalizationBatch(
    string TenantId,
    Guid CorrelationId,
    Guid BatchId,
    DateOnly BusinessDate,
    string RunKey);

public static class DispatchCapitalizationBatchHandler
{
    public static async Task Handle(
        DispatchCapitalizationBatch command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (session.TenantId != command.TenantId || envelope.TenantId != command.TenantId)
            throw new InvalidOperationException("Capitalization dispatch tenant does not match the checkpoint.");
        var stream = await session.Events.FetchForWriting<CapitalizationBatch>(command.BatchId, cancellationToken);
        var batch = stream.Aggregate ?? throw new InvalidOperationException("Capitalization checkpoint is missing.");
        if (!batch.RequestsCheckpointed || batch.RunKey != command.RunKey ||
            batch.BusinessDate != command.BusinessDate || batch.TenantId != command.TenantId)
            throw new InvalidOperationException("Capitalization requests were not durably checkpointed.");

        async Task CompleteBatch()
        {
            var now = timeProvider.GetUtcNow();
            var currencies = batch.Currencies.Length > 0
                ? batch.Currencies
                : AccrualDemoPolicy.SupportedCurrencies;
            session.LastModifiedBy = "accruals-service";
            session.CorrelationId = command.CorrelationId.ToString("D");
            session.CausationId = command.RunKey;
            foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher",
                         "initiator_actor", "initiator_actor_id", "initiator_issuer" })
            {
                if (envelope.Headers.TryGetValue(key, out var value) && value is not null)
                    session.SetHeader(key, value);
            }
            session.SetHeader("service_actor_id", "accruals-service");
            session.SetHeader("service_issuer", "rabbitmq");
            if (!batch.Applied)
                stream.AppendOne(new CapitalizationBatchApplied(now));
            stream.AppendOne(new PeriodCapitalizationCompletionPublished(batch.Id, now));

            foreach (var currency in currencies)
            {
                var requests = batch.Requests.Where(request => request.Currency == currency).ToList();
                var runKey = $"{batch.RunKey}:currency-{currency}";
                await messages.PublishAsync(new PeriodCapitalizationCompletedV1(
                    command.TenantId, command.CorrelationId, AccrualKeys.StableGuid(runKey),
                    batch.BusinessDate, requests.Select(request => request.AccountId).Distinct().Count(),
                    requests.Sum(request => request.Amount), currency)
                {
                    RunKey = runKey,
                    CalculationVersion = batch.CalculationVersion
                }, ScheduledBankDayHandler.Delivery(command.TenantId, runKey));
            }
        }

        if (batch.CompletionPublished) return;
        if (batch.Requests.Count == 0 || batch.Applied)
        {
            await CompleteBatch();
            return;
        }

        foreach (var request in batch.Requests)
        {
            await messages.PublishAsync(new CapitalizeInterestV1(
                command.TenantId, command.CorrelationId, request.AccountId, request.ProductId,
                request.ProductVersion, request.SourceEventId, request.BusinessDate, request.Amount, request.Currency)
            {
                OperationKey = request.OperationKey,
                RunKey = request.RunKey,
                CapitalizationBatchId = command.BatchId,
                CalculationVersion = request.CalculationVersion,
                BasisBalance = request.BasisBalance,
                DayCountConvention = request.DayCountConvention,
                RoundingPolicy = request.RoundingPolicy,
                SourceEventTimestamp = request.SourceEventTimestamp,
                SourceStreamVersion = request.SourceStreamVersion
            }, ScheduledBankDayHandler.Delivery(command.TenantId, request.OperationKey));
        }
    }
}
