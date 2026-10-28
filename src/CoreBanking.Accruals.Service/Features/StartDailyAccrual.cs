using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Accruals.Service;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public static class StartDailyAccrualHandler
{
    public static async Task Handle(
        StartDailyAccrual command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        TimeProvider timeProvider,
        DevelopmentFaultSwitch demoFaultSwitch,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        Validate(command, envelope, session);
        if (demoFaultSwitch.TryConsume(command.RunKey))
        {
            logger.LogWarning("Development-only daily accrual fault injected once; the durable message will use the configured retry policy.");
            throw new DevelopmentDemoFaultException();
        }

        var accounts = await session.Query<AccrualAccountSnapshot>()
            .Where(account => account.OpeningBusinessDate <= command.BusinessDate &&
                              account.Terms != null &&
                              account.Terms.EffectiveFrom <= command.BusinessDate)
            .ToListAsync(cancellationToken);

        if (accounts.Count == 0)
        {
            foreach (var currency in AccrualDemoPolicy.SupportedCurrencies)
                await CompleteEmptyDailyRun(command, envelope, session, messages, currency, timeProvider, cancellationToken);
            return;
        }

        foreach (var group in accounts
                     .Where(account => account.Terms is not null)
                     .GroupBy(account => (account.Terms!.ProductId, account.Terms.ProductVersion, account.Currency)))
        {
            var productId = group.Key.ProductId;
            var productVersion = group.Key.ProductVersion;
            var currency = group.Key.Currency;
            var productRunKey = $"{command.RunKey}:product-{productId:D}:v{productVersion}:currency-{currency}";
            var runId = AccrualKeys.StableGuid(productRunKey);
            var run = new RunDailyAccrualV1(
                command.TenantId,
                command.CorrelationId,
                runId,
                productId,
                productVersion,
                command.BusinessDate,
                currency)
            {
                RunType = "Daily",
                RunKey = productRunKey,
                TimeZoneId = command.TimeZoneId,
                CalculationVersion = command.CalculationVersion
            };
            await messages.PublishAsync(run, ScheduledBankDayHandler.Delivery(command.TenantId, productRunKey));
        }
    }

    private static async Task CompleteEmptyDailyRun(
        StartDailyAccrual command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        string currency,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var runKey = $"{command.RunKey}:empty:currency-{currency}";
        var runId = AccrualKeys.StableGuid(runKey);
        var lockId = AccrualKeys.StableGuid(
            $"{command.TenantId}:{command.BusinessDate:yyyy-MM-dd}:Daily:empty:{currency}").ToString("N");
        var runLock = await session.LoadAsync<AccrualDateRunLock>(lockId, cancellationToken);
        if (runLock is not null && runLock.BatchId != runId)
            throw new InvalidOperationException("An empty daily run cannot be reopened with a different run key.");
        if (runLock is null)
            session.Insert(new AccrualDateRunLock(lockId, runId, command.BusinessDate, "DailyEmpty"));

        var stream = await session.Events.FetchForWriting<AccrualBatch>(runId, cancellationToken);
        var batch = stream.Aggregate;
        if (batch is null)
        {
            var now = timeProvider.GetUtcNow();
            ApplyAudit(session, envelope, runKey, command.CorrelationId);
            stream.AppendOne(new AccrualBatchStarted(
                command.TenantId, runId, command.CorrelationId, Guid.Empty, 0, command.BusinessDate,
                "DailyEmpty", runKey, command.TimeZoneId, command.CalculationVersion,
                now)
            {
                Currency = currency
            });
            stream.AppendOne(new AccrualBatchCompleted(runId, now, 0)
            {
                AccountsProcessed = 0
            });
            stream.AppendOne(new DailyAccrualCompletionPublished(runId, now));
            stream.AppendOne(new AccrualBatchPosted(now));
        }
        else if (batch.RunKey != runKey || batch.BusinessDate != command.BusinessDate ||
                 batch.ProductId != Guid.Empty || batch.ProductVersion != 0 || batch.Currency != currency)
        {
            throw new InvalidOperationException("An empty daily batch id was reused with different run inputs.");
        }
        else if (batch.CompletionPublished)
        {
            return;
        }
        else
        {
            var now = timeProvider.GetUtcNow();
            stream.AppendOne(new DailyAccrualCompletionPublished(runId, now));
            if (!batch.Posted)
                stream.AppendOne(new AccrualBatchPosted(now));
        }

        await messages.PublishAsync(new DailyAccrualCompletedV1(
            command.TenantId, command.CorrelationId, runId, Guid.Empty, 0, command.BusinessDate,
            0, 0m, 0m, currency)
        {
            RunKey = runKey,
            CalculationVersion = command.CalculationVersion
        }, ScheduledBankDayHandler.Delivery(command.TenantId, runKey));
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

    private static void Validate(StartDailyAccrual command, Envelope envelope, IDocumentSession session)
    {
        var expected = $"{command.TenantId}:{command.BusinessDate:yyyy-MM-dd}:Daily:calc-v{command.CalculationVersion}";
        if (string.IsNullOrWhiteSpace(command.TenantId) || command.BusinessDate == default ||
            command.CorrelationId == Guid.Empty || command.TimeZoneId != AccrualDemoPolicy.TimeZoneId ||
            command.CalculationVersion != 1 || command.RunKey != expected ||
            envelope.TenantId != command.TenantId || session.TenantId != command.TenantId)
            throw new InvalidOperationException("Daily accrual command has an invalid tenant, date, time zone, or run key.");
    }
}
