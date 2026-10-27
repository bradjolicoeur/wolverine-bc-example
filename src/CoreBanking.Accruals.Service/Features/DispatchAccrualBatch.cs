using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Contracts.V1;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public sealed record DispatchAccrualBatch(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid ProductId,
    int ProductVersion,
    DateOnly BusinessDate,
    string Currency,
    string RunKey);

public static class DispatchAccrualBatchHandler
{
    public static async Task Handle(
        DispatchAccrualBatch command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (session.TenantId != command.TenantId || envelope.TenantId != command.TenantId)
            throw new InvalidOperationException("Accrual dispatch tenant does not match the batch.");
        var stream = await session.Events.FetchForWriting<AccrualBatch>(command.AccrualRunId, cancellationToken);
        var batch = stream.Aggregate ?? throw new InvalidOperationException("Accrual batch checkpoint is missing.");
        if (!batch.Completed || batch.RunKey != command.RunKey || batch.BusinessDate != command.BusinessDate ||
            batch.ProductId != command.ProductId || batch.ProductVersion != command.ProductVersion ||
            batch.Currency != command.Currency)
            throw new InvalidOperationException("Accrual dispatch does not match a completed calculation checkpoint.");

        if (batch.Results.Count == 0)
        {
            if (batch.CompletionPublished) return;

            var now = timeProvider.GetUtcNow();
            ApplyAudit(session, envelope, command.RunKey, command.CorrelationId);
            if (!batch.Posted)
                stream.AppendOne(new AccrualBatchPosted(now));
            stream.AppendOne(new DailyAccrualCompletionPublished(command.AccrualRunId, now));
            await messages.PublishAsync(new DailyAccrualCompletedV1(
                command.TenantId, command.CorrelationId, command.AccrualRunId, batch.ProductId,
                batch.ProductVersion, command.BusinessDate,
                batch.AccountsProcessed,
                0m, 0m, command.Currency)
            {
                RunKey = command.RunKey,
                CalculationVersion = batch.CalculationVersion
            }, ScheduledBankDayHandler.Delivery(command.TenantId, command.RunKey));
            return;
        }

        foreach (var result in batch.Results)
        {
            await messages.PublishAsync(new PostAccountAccrualV1(
                command.TenantId, command.CorrelationId, command.AccrualRunId, result.AccountId, result.ProductId,
                result.ProductVersion, result.OperationKey, result.SourceEventId, command.RunKey,
                result.BusinessDate, result.AccrualType, result.Amount, result.Currency,
                result.BasisBalance, result.DayCountConvention, result.RoundingPolicy, result.FeeCode,
                result.CalculationVersion, result.SourceEventTimestamp, result.SourceStreamVersion),
                ScheduledBankDayHandler.Delivery(command.TenantId, result.OperationKey));
        }
    }

    private static void ApplyAudit(IDocumentSession session, Envelope envelope, string runKey, Guid correlationId)
    {
        session.LastModifiedBy = "accruals-service";
        session.CorrelationId = correlationId.ToString("D");
        session.CausationId = runKey;
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher",
                     "initiator_actor", "initiator_actor_id", "initiator_issuer" })
        {
            if (envelope.Headers.TryGetValue(key, out var value) && value is not null)
                session.SetHeader(key, value);
        }
        session.SetHeader("service_actor_id", "accruals-service");
        session.SetHeader("service_issuer", "rabbitmq");
        session.SetHeader("source_event_id", runKey);
    }
}
