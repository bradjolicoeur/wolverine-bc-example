using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class AccountTransactionPostedHandler
{
    public static void Before(
        AccountTransactionPostedV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context)
    {
        ValidateContext(message, envelope, tenants);
        if (context.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance message context tenant does not match the account transaction.");
    }

    public static async Task<IStartStream?> Handle(
        AccountTransactionPostedV1 message,
        Envelope envelope,
        IDocumentSession session,
        BankTenantRegistry tenants,
        ILogger<GLJournalTransaction> logger,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ValidateContext(message, envelope, tenants);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match the account transaction.");

        if (message.TransactionType is "HoldPlaced" or "HoldReleased") return null;

        var existing = await session.Events.AggregateStreamAsync<GLJournalTransaction>(
            message.SourceEventId, token: cancellationToken);
        if (existing is not null)
        {
            if (MatchesExistingJournal(existing, message)) return null;
            throw new SourceEventConflictException(message.SourceEventId);
        }

        GLJournalLine[] lines = message.TransactionType switch
        {
            "Deposit" =>
            [
                new GLJournalLine("synthetic-cash", message.Amount),
                new GLJournalLine("deposit-liability", -message.Amount)
            ],
            "Withdrawal" =>
            [
                new GLJournalLine("synthetic-cash", -message.Amount),
                new GLJournalLine("deposit-liability", message.Amount)
            ],
            _ => throw new InvalidOperationException("Unsupported account transaction type.")
        };

        var posted = new GLJournalPosted(
            message.AccountId,
            message.Currency,
            lines,
            timeProvider.GetUtcNow(),
            message.ProductId,
            message.ProductVersion,
            message.BusinessDate,
            message.SourceEventId,
            message.TransactionId,
            nameof(AccountTransactionPostedV1),
            message.OperationKey,
            message.SourceEventTimestamp,
            message.SourceStreamVersion);
        session.LastModifiedBy = envelope.UserName;
        session.CorrelationId = message.CorrelationId.ToString("D");
        session.CausationId = message.SourceEventId.ToString("D");
        session.SetHeader("service_actor_id", "accounts-service");
        session.SetHeader("service_issuer", "rabbitmq");
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher", "source_event_id" })
            session.SetHeader(key, envelope.Headers[key]!);

        logger.LogInformation(
            "Recording balanced {TransactionType} journal for source event {SourceEventId}, tenant {TenantId}",
            message.TransactionType, message.SourceEventId, message.TenantId);
        return await GLJournalPosting.StartStreamAsync(posted, session, cancellationToken);
    }

    public static void ValidateContext(
        AccountTransactionPostedV1 message, Envelope envelope, BankTenantRegistry tenants)
    {
        if (ContextValidationFailures(message, envelope, tenants).Length > 0)
            throw new InvalidOperationException("Untrusted account transaction tenant, publisher, actor, or contract context.");
    }

    internal static string[] ContextValidationFailures(
        AccountTransactionPostedV1 message, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        var failures = new List<string>();
        if (message.ContractVersion != 1 ||
            string.IsNullOrWhiteSpace(message.TenantId) ||
            message.CorrelationId == Guid.Empty ||
            message.AccountId == Guid.Empty ||
            message.ProductId == Guid.Empty ||
            message.ProductVersion <= 0 ||
            message.TransactionId == Guid.Empty ||
            message.SourceEventId == Guid.Empty ||
            message.TransactionId != message.SourceEventId ||
            string.IsNullOrWhiteSpace(message.OperationKey) || message.OperationKey.Length > 128 ||
            message.OperationKey.Any(character => character is < '!' or > '~') ||
            message.BusinessDate == default ||
            message.Amount <= 0 ||
            decimal.Round(message.Amount, 2) != message.Amount ||
            (message.SourceEventTimestamp is { } sourceTimestamp && sourceTimestamp == default) ||
            message.SourceStreamVersion is <= 0 ||
            message.Currency is not ("USD" or "CAD" or "EUR") ||
            message.TransactionType is not ("Deposit" or "Withdrawal" or "HoldPlaced" or "HoldReleased"))
            failures.Add("account-transaction-contract");
        if (envelope.TenantId != message.TenantId)
            failures.Add("envelope-tenant");
        if (!headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId)
            failures.Add("tenant-header");
        if (!headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenant, issuer))
            failures.Add("tenant-issuer-allowlist");
        if (!headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor))
            failures.Add("actor-header");
        else if (actor != envelope.UserName)
            failures.Add("actor-user-name");
        if (!headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject))
            failures.Add("actor-id-header");
        if (!headers.TryGetValue("source_event_id", out var sourceEventId) ||
            sourceEventId != message.SourceEventId.ToString("D"))
            failures.Add("source-event-id");
        if (!headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "human")
            failures.Add("actor-kind");
        if (!headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accounts-service")
            failures.Add("authenticated-service");
        if (headers.ContainsKey("service_token"))
            failures.Add("service-token-absent");
        if (!headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accounts.Api")
            failures.Add("publisher-header");
        if (envelope.Source != publisher)
            failures.Add("envelope-source");
        return failures.ToArray();
    }

    private static bool MatchesExistingJournal(GLJournalTransaction journal, AccountTransactionPostedV1 message)
    {
        var cashAmount = message.TransactionType == "Deposit" ? message.Amount : -message.Amount;
        var liabilityAmount = -cashAmount;
        var lines = journal.Lines;
        return journal.Id == message.SourceEventId &&
               journal.AccountId == message.AccountId &&
               journal.SourceEventId == message.SourceEventId &&
               journal.TransactionId == message.TransactionId &&
               journal.SourceFactType == nameof(AccountTransactionPostedV1) &&
               journal.OperationKey == message.OperationKey &&
               journal.Currency == message.Currency &&
               journal.ProductId == message.ProductId &&
               journal.ProductVersion == message.ProductVersion &&
               journal.BusinessDate == message.BusinessDate &&
               journal.SourceStreamVersion == message.SourceStreamVersion &&
               lines is { Length: 2 } &&
               lines.Any(line => line.Account == "synthetic-cash" && line.Amount == cashAmount) &&
               lines.Any(line => line.Account == "deposit-liability" && line.Amount == liabilityAmount);
    }
}
