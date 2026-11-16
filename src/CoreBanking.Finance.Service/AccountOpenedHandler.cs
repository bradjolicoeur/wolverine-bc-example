using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class AccountOpenedHandler
{
    public static void ValidateContext(AccountOpened message, Envelope envelope, BankTenantRegistry tenants)
    {
        if (ContextValidationFailures(message, envelope, tenants).Length > 0)
            throw new InvalidOperationException("Untrusted account-opening tenant, publisher or actor context.");
    }

    internal static string[] ContextValidationFailures(AccountOpened message, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        var failures = new List<string>();
        if (message.ContractVersion != 1 || message.AccountId == Guid.Empty ||
            message.OpenedAt == default ||
            message.OpeningAmount < 0 || decimal.Round(message.OpeningAmount, 2) != message.OpeningAmount ||
            message.Currency is not ("USD" or "CAD" or "EUR") ||
            !Guid.TryParse(message.PartyId, out var partyId) || partyId == Guid.Empty ||
            message.BusinessDate is null ||
            !ValidTerms(message.Terms, message.Currency, message.BusinessDate.Value))
            failures.Add("account-opening-contract");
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
        if (headers.TryGetValue("source_event_id", out var sourceEventId) &&
            sourceEventId != message.AccountId.ToString("D"))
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

    private static bool ValidTerms(AccountProductTermsSnapshotV1? terms, string currency, DateOnly businessDate) =>
        terms is not null &&
        terms.ProductId != Guid.Empty &&
        terms.ProductVersion > 0 &&
        terms.EffectiveFrom <= businessDate &&
        terms.Currency == currency &&
        terms.AnnualInterestRate is >= 0 and <= 1 &&
        terms.DayCountConvention is "Actual365" or "Actual360" &&
        terms.RoundingPolicy is "ToEven" or "AwayFromZero" &&
        terms.FeeRules is { Length: <= 100 } &&
        terms.FeeRules.All(fee => fee is not null && !string.IsNullOrWhiteSpace(fee.Code) &&
            fee.Code.Length <= 64 && fee.Amount >= 0 && decimal.Round(fee.Amount, 2) == fee.Amount) &&
        terms.FeeRules.Select(fee => fee.Code).Distinct(StringComparer.Ordinal).Count() == terms.FeeRules.Length;

    public static void Before(AccountOpened message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context)
    {
        ValidateContext(message, envelope, tenants);
        if (context.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance message context tenant does not match the contract.");
    }

    public static async Task<IStartStream?> Handle(
        AccountOpened message, Envelope envelope, IDocumentSession session,
        BankTenantRegistry tenants, ILogger<GLJournalTransaction> logger, CancellationToken cancellationToken)
    {
        ValidateContext(message, envelope, tenants);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match the envelope.");

        // The account id is the journal stream id: a new envelope cannot create a second journal.
        var existing = await session.Events.AggregateStreamAsync<GLJournalTransaction>(
            message.AccountId, token: cancellationToken);
        if (existing is not null)
        {
            if (MatchesExistingJournal(existing, message)) return null;
            throw new SourceEventConflictException(message.AccountId);
        }

        session.LastModifiedBy = envelope.UserName;
        session.CorrelationId = envelope.CorrelationId;
        session.CausationId = envelope.Id.ToString();
        session.SetHeader("service_actor_id", "accounts-service");
        session.SetHeader("service_issuer", "rabbitmq");
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher" })
            session.SetHeader(key, envelope.Headers[key]!);
        if (envelope.Headers.TryGetValue("source_event_id", out var sourceEventId))
            session.SetHeader("source_event_id", sourceEventId!);

        logger.LogInformation("Recording initial balanced journal for account {AccountId}, tenant {TenantId}",
            message.AccountId, message.TenantId);
        var posted = new GLJournalPosted(message.AccountId, message.Currency,
            [new("synthetic-cash", message.OpeningAmount), new("deposit-liability", -message.OpeningAmount)],
            message.OpenedAt, message.Terms!.ProductId, message.Terms.ProductVersion, message.BusinessDate,
            message.AccountId, SourceFactType: nameof(AccountOpened), SourceEventTimestamp: message.OpenedAt)
        {
            SourceFactFingerprint = Fingerprint(message)
        };
        return await GLJournalPosting.StartStreamAsync(posted, session, cancellationToken);
    }

    private static bool MatchesExistingJournal(GLJournalTransaction journal, AccountOpened message)
    {
        var terms = message.Terms;
        var lines = journal.Lines;
        return journal.Id == message.AccountId &&
               journal.AccountId == message.AccountId &&
               journal.SourceEventId == message.AccountId &&
               journal.SourceFactType == nameof(AccountOpened) &&
               journal.Currency == message.Currency &&
               journal.ProductId == terms?.ProductId &&
               journal.ProductVersion == terms?.ProductVersion &&
               journal.BusinessDate == message.BusinessDate &&
               (journal.SourceFactFingerprint is null ||
                journal.SourceFactFingerprint == Fingerprint(message)) &&
               lines is { Length: 2 } &&
               lines.Any(line => line.Account == "synthetic-cash" && line.Amount == message.OpeningAmount) &&
               lines.Any(line => line.Account == "deposit-liability" && line.Amount == -message.OpeningAmount);
    }

    private static string Fingerprint(AccountOpened message)
    {
        var terms = message.Terms!;
        var fact = new
        {
            message.AccountId,
            message.PartyId,
            OpeningAmount = CanonicalDecimal(message.OpeningAmount),
            message.Currency,
            message.BusinessDate,
            Terms = new
            {
                terms.ProductId,
                terms.ProductVersion,
                terms.EffectiveFrom,
                terms.Currency,
                AnnualInterestRate = CanonicalDecimal(terms.AnnualInterestRate),
                FeeRules = terms.FeeRules.OrderBy(rule => rule.Code, StringComparer.Ordinal)
                    .Select(rule => new { rule.Code, Amount = CanonicalDecimal(rule.Amount) }).ToArray(),
                terms.DayCountConvention,
                terms.RoundingPolicy
            }
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fact)));
    }

    private static string CanonicalDecimal(decimal value) =>
        value.ToString("G29", CultureInfo.InvariantCulture);
}
