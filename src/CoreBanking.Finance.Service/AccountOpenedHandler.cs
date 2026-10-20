using CoreBanking.Accounts.Contracts;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class AccountOpenedHandler
{
    public static void ValidateContext(AccountOpened message, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (message.ContractVersion != 1 || message.AccountId == Guid.Empty ||
            message.OpeningAmount < 0 || decimal.Round(message.OpeningAmount, 2) != message.OpeningAmount ||
            message.Currency != "USD" ||
            envelope.TenantId != message.TenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenant, issuer) ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) ||
            actor != envelope.UserName ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            headers.TryGetValue("source_event_id", out var sourceEventId) && sourceEventId != message.AccountId.ToString("D") ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "human" ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accounts-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accounts.Api" ||
            envelope.Source != publisher)
            throw new InvalidOperationException("Untrusted account-opening tenant, publisher or actor context.");
    }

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
        if (existing is not null) return null;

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
        return MartenOps.StartStream<GLJournalTransaction>(message.AccountId,
            new GLJournalPosted(message.AccountId, message.Currency,
                [new("synthetic-cash", message.OpeningAmount), new("deposit-liability", -message.OpeningAmount)],
                message.OpenedAt));
    }
}
