using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Accruals.Service;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public static class RunDailyAccrualHandler
{
    public static async Task Handle(
        RunDailyAccrualV1 command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        Validate(command, envelope, session);
        var lockId = AccrualKeys.StableGuid(
            $"{command.TenantId}:{command.BusinessDate:yyyy-MM-dd}:Daily:{command.ProductId:D}:v{command.ProductVersion}:currency-{command.Currency}").ToString("N");
        var runLock = await session.LoadAsync<AccrualDateRunLock>(lockId, cancellationToken);
        if (runLock is not null && runLock.BatchId != command.AccrualRunId)
            throw new InvalidOperationException("A completed or started business date cannot be recalculated with a different version or run key.");
        if (runLock is null)
            session.Insert(new AccrualDateRunLock(lockId, command.AccrualRunId, command.BusinessDate, "Daily"));
        var stream = await session.Events.FetchForWriting<AccrualBatch>(command.AccrualRunId, cancellationToken);
        var batch = stream.Aggregate;
        var computedResults = new List<AccrualCalculated>();
        if (batch is null)
        {
            var now = timeProvider.GetUtcNow();
            ApplyAudit(session, envelope, command.RunKey, command.CorrelationId);
            stream.AppendOne(new AccrualBatchStarted(
                command.TenantId, command.AccrualRunId, command.CorrelationId, command.ProductId,
                command.ProductVersion, command.BusinessDate, command.RunType, command.RunKey,
                command.TimeZoneId, command.CalculationVersion, now)
            {
                Currency = command.Currency
            });

            var accounts = await session.Query<AccrualAccountSnapshot>()
                .Where(account => account.Status != "Closed" && account.OpeningBusinessDate <= command.BusinessDate &&
                                  account.Terms != null &&
                                  account.Terms.ProductId == command.ProductId &&
                                  account.Terms.ProductVersion == command.ProductVersion &&
                                  account.Terms.EffectiveFrom <= command.BusinessDate &&
                                  account.Currency == command.Currency)
                .ToListAsync(cancellationToken);
            foreach (var account in accounts.OrderBy(account => account.Id))
            {
                var basis = account.BalanceAsOf(command.BusinessDate);
                var latest = account.LatestInputAsOf(command.BusinessDate);
                var sourceTimestamp = latest?.SourceEventTimestamp ?? account.OpenedAt;
                var sourceVersion = latest?.SourceStreamVersion ?? account.OpeningStreamVersion;
                var terms = account.Terms!;
                var interest = CalculateInterest(basis, terms.AnnualInterestRate, terms.DayCountConvention, terms.RoundingPolicy);
                if (interest > 0)
                {
                    var operationKey = $"{command.RunKey}:account-{account.Id:D}:interest";
                    var result = new AccrualCalculated(
                        account.Id, command.ProductId, command.ProductVersion, AccrualKeys.StableGuid(operationKey),
                        operationKey, "InterestAccrued", null, command.BusinessDate, basis, account.Currency,
                        interest, terms.DayCountConvention, terms.RoundingPolicy, command.CalculationVersion,
                        sourceTimestamp, sourceVersion);
                    stream.AppendOne(result);
                    computedResults.Add(result);
                }

                foreach (var fee in terms.FeeRules.OrderBy(rule => rule.Code, StringComparer.Ordinal))
                {
                    var operationKey = $"{command.RunKey}:account-{account.Id:D}:fee-{fee.Code}";
                    var feeAmount = Round(fee.Amount, terms.RoundingPolicy);
                    if (feeAmount <= 0) continue;
                    var result = new AccrualCalculated(
                        account.Id, command.ProductId, command.ProductVersion, AccrualKeys.StableGuid(operationKey),
                        operationKey, "FeeAssessed", fee.Code, command.BusinessDate, basis, account.Currency,
                        feeAmount, terms.DayCountConvention, terms.RoundingPolicy, command.CalculationVersion,
                        sourceTimestamp, sourceVersion);
                    stream.AppendOne(result);
                    computedResults.Add(result);
                }
            }
            stream.AppendOne(new AccrualBatchCompleted(
                command.AccrualRunId, now, computedResults.Count)
            {
                AccountsProcessed = accounts.Count
            });
        }
        else if (batch.RunKey != command.RunKey || batch.BusinessDate != command.BusinessDate ||
                 batch.ProductId != command.ProductId || batch.ProductVersion != command.ProductVersion ||
                 batch.Currency != command.Currency)
        {
            throw new InvalidOperationException("An accrual batch id was reused for a different business run.");
        }

        await messages.PublishAsync(new DispatchAccrualBatch(
            command.TenantId, command.CorrelationId, command.AccrualRunId, command.ProductId,
            command.ProductVersion, command.BusinessDate, command.Currency, command.RunKey),
            ScheduledBankDayHandler.Delivery(command.TenantId, command.RunKey));
    }

    private static decimal CalculateInterest(decimal basis, decimal annualRate, string dayCount, string rounding)
    {
        if (basis <= 0 || annualRate <= 0) return 0;
        var days = dayCount switch { "Actual365" => 365m, "Actual360" => 360m, _ => throw new InvalidOperationException("Unsupported day-count convention.") };
        return Round(basis * annualRate / days, rounding);
    }

    private static decimal Round(decimal amount, string policy) => decimal.Round(amount, 2, policy switch
    {
        "ToEven" => MidpointRounding.ToEven,
        "AwayFromZero" => MidpointRounding.AwayFromZero,
        _ => throw new InvalidOperationException("Unsupported rounding policy.")
    });

    private static void Validate(RunDailyAccrualV1 command, Envelope envelope, IDocumentSession session)
    {
        var expectedKey = $"{command.TenantId}:{command.BusinessDate:yyyy-MM-dd}:Daily:calc-v{command.CalculationVersion}:product-{command.ProductId:D}:v{command.ProductVersion}:currency-{command.Currency}";
        if (command.ContractVersion != 1 || command.AccrualRunId == Guid.Empty ||
            command.CorrelationId == Guid.Empty || command.ProductId == Guid.Empty || command.ProductVersion <= 0 ||
            command.BusinessDate == default || command.RunType != "Daily" ||
            command.TimeZoneId != AccrualDemoPolicy.TimeZoneId || command.CalculationVersion != 1 ||
            command.Currency is not ("USD" or "CAD" or "EUR") ||
            command.RunKey != expectedKey || envelope.TenantId != command.TenantId ||
            session.TenantId != command.TenantId)
            throw new InvalidOperationException("Daily accrual message tenant, key, date, or calculation version is invalid.");
    }

    private static void ApplyAudit(IDocumentSession session, Envelope envelope, string runKey, Guid correlationId)
    {
        session.LastModifiedBy = "accruals-service";
        session.CorrelationId = correlationId.ToString("D");
        session.CausationId = runKey;
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher",
                     "initiator_actor", "initiator_actor_id", "initiator_issuer" })
        {
            if (envelope.Headers.TryGetValue(key, out var value))
                session.SetHeader(key, value);
        }
        session.SetHeader("service_actor_id", "accruals-service");
        session.SetHeader("service_issuer", "rabbitmq");
        session.SetHeader("source_event_id", runKey);
    }
}
