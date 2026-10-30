using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Accruals.Service.Messaging;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public static class RecordAccountAccrualHandler
{
    public static async Task Handle(
        AccountAccrualPostedV1 message,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        AccountEventContext.Validate(message, envelope, tenants);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Accrual account event tenant does not match the session.");
        var account = await session.LoadAsync<AccrualAccountSnapshot>(message.AccountId, cancellationToken)
            ?? throw new InvalidOperationException("Accrual account opening input has not arrived.");
        if (account.TenantId != message.TenantId || account.Currency != message.Currency ||
            account.Terms?.ProductId != message.ProductId || account.Terms.ProductVersion != message.ProductVersion)
            throw new InvalidOperationException("Account accrual event conflicts with its immutable accrual terms.");

        if (!account.HasSourceEvent(message.SourceEventId))
        {
            account.Transactions.Add(new AccrualAccountTransaction(
                message.SourceEventId,
                message.AccrualType,
                message.Amount,
                message.Currency,
                message.BusinessDate,
                message.AccountEventTimestamp,
                message.AccountEventStreamVersion));
            session.Store(account);
        }

        if (message.AccrualType == "InterestCapitalized")
        {
            await AcknowledgeCapitalization(message, envelope, session, messages, timeProvider, cancellationToken);
            return;
        }

        var stream = await session.Events.FetchForWriting<AccrualBatch>(message.AccrualRunId, cancellationToken);
        var batch = stream.Aggregate ?? throw new InvalidOperationException("Daily accrual checkpoint has not arrived.");
        var result = batch.Results.SingleOrDefault(candidate => candidate.SourceEventId == message.SourceEventId);
        if (result is null || result.AccountId != message.AccountId || result.OperationKey != message.OperationKey ||
            result.Amount != message.Amount || result.AccrualType != message.AccrualType ||
            batch.RunKey != message.RunKey || batch.BusinessDate != message.BusinessDate)
            throw new InvalidOperationException("Account accrual acknowledgement does not match its durable calculation result.");

        var now = timeProvider.GetUtcNow();
        ApplyAudit(session, envelope, message.OperationKey, message.CorrelationId);
        if (!batch.AcknowledgedSourceEventIds.Contains(message.SourceEventId))
            stream.AppendOne(new AccrualPostingAcknowledged(message.AccountId, message.SourceEventId, now));

        if (message.AccrualType == "InterestAccrued")
        {
            await messages.PublishAsync(new InterestAccruedV1(
                message.TenantId, message.CorrelationId, message.AccrualRunId, message.AccountId,
                message.ProductId, message.ProductVersion, message.SourceEventId, message.BusinessDate,
                message.Amount, message.Currency)
            {
                RunKey = message.RunKey,
                BasisBalance = message.BasisBalance,
                DayCountConvention = message.DayCountConvention,
                RoundingPolicy = message.RoundingPolicy,
                CalculationVersion = message.CalculationVersion,
                SourceEventTimestamp = message.SourceEventTimestamp,
                SourceStreamVersion = message.SourceStreamVersion
            }, FactDelivery(message.TenantId, message.OperationKey, message.SourceEventId));
        }
        else if (message.AccrualType == "FeeAssessed")
        {
            await messages.PublishAsync(new FeeAssessedV1(
                message.TenantId, message.CorrelationId, message.AccrualRunId, message.AccountId,
                message.ProductId, message.ProductVersion, message.SourceEventId, message.BusinessDate,
                message.Amount, message.Currency, message.FeeCode
                    ?? throw new InvalidOperationException("Fee assessment is missing its fee code."))
            {
                RunKey = message.RunKey,
                BasisBalance = message.BasisBalance,
                DayCountConvention = message.DayCountConvention,
                RoundingPolicy = message.RoundingPolicy,
                CalculationVersion = message.CalculationVersion,
                SourceEventTimestamp = message.SourceEventTimestamp,
                SourceStreamVersion = message.SourceStreamVersion
            }, FactDelivery(message.TenantId, message.OperationKey, message.SourceEventId));
        }
        else
        {
            throw new InvalidOperationException($"Unknown account accrual type {message.AccrualType}.");
        }

        var allAcknowledged = batch.Results.All(candidate =>
            batch.AcknowledgedSourceEventIds.Contains(candidate.SourceEventId) ||
            candidate.SourceEventId == message.SourceEventId);
        if (allAcknowledged && !batch.CompletionPublished)
        {
            if (!batch.Posted)
                stream.AppendOne(new AccrualBatchPosted(now));
            stream.AppendOne(new DailyAccrualCompletionPublished(batch.Id, now));
            var currency = batch.Results.Select(result => result.Currency).Distinct(StringComparer.Ordinal).Single();
            if (currency != batch.Currency)
                throw new InvalidOperationException("Daily accrual results contain a currency different from the batch currency.");
            await messages.PublishAsync(new DailyAccrualCompletedV1(
                message.TenantId, message.CorrelationId, message.AccrualRunId, batch.ProductId,
                batch.ProductVersion, batch.BusinessDate, batch.AccountsProcessed,
                batch.Results.Where(result => result.AccrualType == "InterestAccrued").Sum(result => result.Amount),
                batch.Results.Where(result => result.AccrualType == "FeeAssessed").Sum(result => result.Amount),
                batch.Currency)
            {
                RunKey = batch.RunKey,
                CalculationVersion = batch.CalculationVersion
            }, ScheduledBankDayHandler.Delivery(message.TenantId, batch.RunKey));
        }
    }

    private static async Task AcknowledgeCapitalization(
        AccountAccrualPostedV1 message,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        // Different accounts acknowledge the same batch concurrently; serialize its completion decision.
        var stream = await session.Events.FetchForExclusiveWriting<CapitalizationBatch>(message.AccrualRunId, cancellationToken);
        var batch = stream.Aggregate ?? throw new InvalidOperationException("Capitalization checkpoint has not arrived.");
        var request = batch.Requests.SingleOrDefault(candidate => candidate.SourceEventId == message.SourceEventId);
        if (request is null || request.AccountId != message.AccountId || request.OperationKey != message.OperationKey ||
            request.Amount != message.Amount || request.RunKey != message.RunKey ||
            request.BusinessDate != message.BusinessDate || request.Currency != message.Currency ||
            request.CalculationVersion != message.CalculationVersion ||
            message.CorrelationId != batch.CorrelationId || !batch.RequestsCheckpointed)
            throw new InvalidOperationException("Account capitalization acknowledgement does not match its durable request.");

        var now = timeProvider.GetUtcNow();
        ApplyAudit(session, envelope, message.OperationKey, message.CorrelationId);
        if (!batch.AppliedSourceEventIds.Contains(message.SourceEventId))
            stream.AppendOne(new CapitalizationApplied(message.AccountId, message.SourceEventId, now));

        var allApplied = batch.Requests.All(candidate => batch.AppliedSourceEventIds.Contains(candidate.SourceEventId) ||
                                                         candidate.SourceEventId == message.SourceEventId);
        if (!batch.CompletionPublished && allApplied)
        {
            if (!batch.Applied)
                stream.AppendOne(new CapitalizationBatchApplied(now));
            stream.AppendOne(new PeriodCapitalizationCompletionPublished(batch.Id, now));
            var currencies = batch.Currencies.Length > 0
                ? batch.Currencies
                : AccrualDemoPolicy.SupportedCurrencies;
            foreach (var currency in currencies)
            {
                var requests = batch.Requests.Where(request => request.Currency == currency).ToList();
                var completion = PeriodCapitalizationIdentity.CreateCompletion(
                    batch.TenantId, batch.CorrelationId, batch.RunKey, batch.BusinessDate,
                    requests.Select(request => request.AccountId).Distinct().Count(),
                    requests.Sum(request => request.Amount), currency, batch.CalculationVersion);
                await messages.PublishAsync(
                    completion, ScheduledBankDayHandler.Delivery(batch.TenantId, completion.RunKey));
            }
        }
    }

    private static DeliveryOptions FactDelivery(string tenantId, string operationKey, Guid sourceEventId)
    {
        var options = ScheduledBankDayHandler.Delivery(tenantId, operationKey);
        options.Headers["source_event_id"] = sourceEventId.ToString("D");
        options.Headers["initiator_actor"] = "CoreBanking.Accounts.Api";
        options.Headers["initiator_actor_id"] = "accounts-service";
        options.Headers["initiator_issuer"] = "rabbitmq";
        options.Headers["initiator_publisher"] = "CoreBanking.Accounts.Api";
        return options;
    }

    private static void ApplyAudit(IDocumentSession session, Envelope envelope, string operationKey, Guid correlationId)
    {
        session.LastModifiedBy = "accruals-service";
        session.CorrelationId = correlationId.ToString("D");
        session.CausationId = operationKey;
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher",
                     "initiator_actor", "initiator_actor_id", "initiator_issuer" })
        {
            if (envelope.Headers.TryGetValue(key, out var value) && value is not null)
                session.SetHeader(key, value);
        }
        session.SetHeader("service_actor_id", "accruals-service");
        session.SetHeader("service_issuer", "rabbitmq");
        session.SetHeader("source_event_id", operationKey);
    }
}
