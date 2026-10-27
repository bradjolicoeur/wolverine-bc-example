using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreBanking.Accounts.Api.Messaging;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Accounts.Api.Features;

internal sealed record AccountAccrualIdempotencyRecord(
    string Id, string RequestDigest, Guid TransactionId, AccountAccrualPostedV1 PublishedFact);

internal static class AccountAccrualPosting
{
    public static async Task Apply(
        string tenantId,
        Guid correlationId,
        Guid accrualRunId,
        Guid accountId,
        Guid productId,
        int productVersion,
        string operationKey,
        Guid sourceEventId,
        string runKey,
        DateOnly businessDate,
        string accrualType,
        decimal amount,
        string currency,
        decimal basisBalance,
        string dayCountConvention,
        string roundingPolicy,
        string? feeCode,
        int calculationVersion,
        DateTimeOffset? sourceEventTimestamp,
        long? sourceStreamVersion,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        if (session.TenantId != tenantId || envelope.TenantId != tenantId)
            throw new RejectedAccrualCommandException("Accrual tenant does not match the Accounts session.");
        var id = Digest(string.Concat(tenantId, "\n", operationKey));
        var digest = Digest(string.Join('\n',
            accountId.ToString("D"), productId.ToString("D"), productVersion.ToString(CultureInfo.InvariantCulture),
            runKey, businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), accrualType,
            amount.ToString("G29", CultureInfo.InvariantCulture), currency,
            basisBalance.ToString("G29", CultureInfo.InvariantCulture), dayCountConvention, feeCode ?? string.Empty,
            roundingPolicy, calculationVersion.ToString(CultureInfo.InvariantCulture),
            sourceEventTimestamp?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            sourceStreamVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty));
        var prior = await session.LoadAsync<AccountAccrualIdempotencyRecord>(id, cancellationToken);
        if (prior is not null)
        {
            if (prior.RequestDigest != digest || prior.TransactionId != sourceEventId)
                throw new RejectedAccrualCommandException("Stable accrual key was reused with different calculation inputs.");
            await PublishFact(messages, prior.PublishedFact);
            return;
        }

        var stream = await session.Events.FetchForWriting<DepositAccount>(accountId, cancellationToken);
        var account = stream.Aggregate;
        if (account is null || account.Status == "Closed")
            throw new RejectedAccrualCommandException("Accrual account is missing or closed.");
        if (account.Terms is null || account.Terms.ProductId != productId || account.Terms.ProductVersion != productVersion ||
            account.Currency != currency || account.Terms.DayCountConvention != dayCountConvention ||
            account.Terms.RoundingPolicy != roundingPolicy ||
            account.LatestBusinessDate is { } latest && businessDate < latest)
            throw new RejectedAccrualCommandException("Accrual terms or date do not match the account's current state.");
        if (accrualType is not ("InterestAccrued" or "FeeAssessed" or "InterestCapitalized"))
            throw new RejectedAccrualCommandException("Unsupported accrual posting type.");
        if (accrualType == "FeeAssessed" && amount > account.CurrentBalance)
            throw new RejectedAccrualCommandException("Synthetic fee exceeds the account balance.");
        if (accrualType == "InterestCapitalized" && amount > account.AccruedInterest)
            throw new RejectedAccrualCommandException("Capitalization exceeds recorded uncapitalized interest.");

        var postedAt = DateTimeOffset.UtcNow;
        var accountEventStreamVersion = stream.CurrentVersion + 1;
        var transactionId = sourceEventId;
        session.LastModifiedBy = "accruals-service";
        session.CorrelationId = correlationId.ToString("D");
        session.CausationId = operationKey;
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher", "source_event_id",
                     "initiator_actor", "initiator_actor_id", "initiator_issuer" })
        {
            if (envelope.Headers.TryGetValue(key, out var value) && value is not null)
                session.SetHeader(key, value);
        }
        session.SetHeader("service_actor_id", "accruals-service");
        session.SetHeader("service_issuer", "rabbitmq");
        var fact = new AccountAccrualPostedV1(
            tenantId, correlationId, accrualRunId, accountId, productId, productVersion, sourceEventId,
            operationKey, runKey, businessDate, accrualType, feeCode, amount, basisBalance, currency,
            dayCountConvention, roundingPolicy, calculationVersion, sourceEventTimestamp, sourceStreamVersion,
            postedAt, accountEventStreamVersion);
        session.Insert(new AccountAccrualIdempotencyRecord(id, digest, transactionId, fact));
        stream.AppendOne(new AccountAccrualPosted(
            transactionId, sourceEventId, productId, productVersion, operationKey, runKey,
            accrualType, feeCode, amount, currency,
            businessDate, basisBalance, dayCountConvention, roundingPolicy, calculationVersion,
            sourceEventTimestamp, sourceStreamVersion, postedAt));
        await PublishFact(messages, fact);
    }

    private static ValueTask PublishFact(IMessageContext messages, AccountAccrualPostedV1 fact) =>
        messages.PublishAsync(fact, new DeliveryOptions
        {
            TenantId = fact.TenantId,
            Headers =
            {
                ["actor_kind"] = "service",
                ["actor"] = "CoreBanking.Accruals.Service",
                ["actor_id"] = "accruals-service",
                ["issuer"] = "rabbitmq",
                ["tenant_id"] = fact.TenantId,
                ["publisher"] = "CoreBanking.Accounts.Api",
                ["source_event_id"] = fact.SourceEventId.ToString("D"),
                ["service_actor_id"] = "accruals-service",
                ["service_issuer"] = "rabbitmq"
            }
        });

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

public static class ApplyAccountAccrualHandler
{
    public static Task Handle(
        PostAccountAccrualV1 command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken) =>
        AccountAccrualPosting.Apply(
            command.TenantId, command.CorrelationId, command.AccrualRunId, command.AccountId, command.ProductId,
            command.ProductVersion, command.OperationKey, command.SourceEventId, command.RunKey,
            command.BusinessDate, command.AccrualType, command.Amount, command.Currency, command.BasisBalance,
            command.DayCountConvention, command.RoundingPolicy, command.FeeCode, command.CalculationVersion,
            command.SourceEventTimestamp, command.SourceStreamVersion, envelope, session, messages, cancellationToken);
}
