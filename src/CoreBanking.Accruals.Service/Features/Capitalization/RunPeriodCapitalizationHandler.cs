using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Contracts;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Accruals.Service;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public static class RunPeriodCapitalizationHandler
{
    public static async Task Handle(
        RunPeriodCapitalization command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var expectedKey = PeriodCapitalizationIdentity.RootRunKey(
            command.TenantId, command.BusinessDate, command.CalculationVersion);
        if (command.BusinessDate == default ||
            command.BusinessDate.Day != DateTime.DaysInMonth(command.BusinessDate.Year, command.BusinessDate.Month) ||
            command.TimeZoneId != AccrualDemoPolicy.TimeZoneId || command.CalculationVersion != 1 ||
            command.RunKey != expectedKey || command.CorrelationId != AccrualIdentity.StableGuid(expectedKey) ||
            envelope.TenantId != command.TenantId || session.TenantId != command.TenantId)
            throw new InvalidOperationException("Capitalization requires a valid tenant-scoped month-end business date and run key.");

        var batchId = AccrualKeys.StableGuid(command.RunKey);
        var lockId = AccrualKeys.StableGuid(
            $"{command.TenantId}:{command.BusinessDate:yyyy-MM}:Capitalization").ToString("N");
        var runLock = await session.LoadAsync<AccrualDateRunLock>(lockId, cancellationToken);
        if (runLock is not null && runLock.BatchId != batchId)
            throw new InvalidOperationException("A month-end capitalization period cannot be reopened or recalculated.");
        if (runLock is null)
            session.Insert(new AccrualDateRunLock(lockId, batchId, command.BusinessDate, "Capitalization"));

        var stream = await session.Events.FetchForWriting<CapitalizationBatch>(batchId, cancellationToken);
        var batch = stream.Aggregate;
        if (batch is not null &&
            (batch.Id != batchId || batch.TenantId != command.TenantId || batch.BusinessDate != command.BusinessDate ||
             batch.RunKey != command.RunKey || batch.CalculationVersion != command.CalculationVersion ||
             batch.CorrelationId != command.CorrelationId))
            throw new InvalidOperationException("Capitalization replay conflicts with its existing root run facts.");
        var computedRequests = new List<CapitalizationRequested>();
        if (batch is null)
        {
            var now = timeProvider.GetUtcNow();
            ApplyAudit(session, envelope, command.RunKey, command.CorrelationId);
            stream.AppendOne(new CapitalizationBatchStarted(
                command.TenantId, batchId, command.CorrelationId, command.BusinessDate, command.RunKey,
                command.TimeZoneId, command.CalculationVersion, now));
            var accounts = await session.Query<AccrualAccountSnapshot>()
                .Where(account => account.Status != "Closed" && account.OpeningBusinessDate <= command.BusinessDate)
                .ToListAsync(cancellationToken);
            foreach (var account in accounts.OrderBy(account => account.Id))
            {
                var terms = account.Terms;
                if (terms is null || terms.Currency != account.Currency) continue;
                var outstanding = account.Transactions
                    .Where(transaction => transaction.BusinessDate <= command.BusinessDate)
                    .Sum(transaction => transaction.TransactionType switch
                    {
                        "InterestAccrued" => transaction.Amount,
                        "InterestCapitalized" => -transaction.Amount,
                        _ => 0m
                    });
                outstanding = decimal.Round(Math.Max(0m, outstanding), 2, MidpointRounding.ToEven);
                if (outstanding <= 0) continue;
                var operationKey = $"{command.RunKey}:account-{account.Id:D}:capitalize";
                var latest = account.LatestInputAsOf(command.BusinessDate);
                var basis = account.BalanceAsOf(command.BusinessDate);
                var request = new CapitalizationRequested(
                    command.TenantId, account.Id, terms.ProductId, terms.ProductVersion,
                    AccrualKeys.StableGuid(operationKey), operationKey, command.RunKey,
                    command.BusinessDate, outstanding, account.Currency, command.CalculationVersion,
                    basis, terms.DayCountConvention, terms.RoundingPolicy,
                    latest?.SourceEventTimestamp ?? account.OpenedAt, latest?.SourceStreamVersion,
                    now);
                stream.AppendOne(request);
                computedRequests.Add(request);
            }
            var currencies = AccrualDemoPolicy.SupportedCurrencies;
            stream.AppendOne(new CapitalizationRequestsCheckpointed(
                batchId, now, computedRequests.Count)
            {
                Currencies = currencies
            });
        }
        else if (!batch.RequestsCheckpointed)
        {
            throw new InvalidOperationException("Capitalization batch checkpoint is incomplete and must be resumed by replay.");
        }

        await messages.PublishAsync(new DispatchCapitalizationBatch(
            command.TenantId, command.CorrelationId, batchId, command.BusinessDate, command.RunKey),
            ScheduledBankDayHandler.Delivery(command.TenantId, command.RunKey));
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
