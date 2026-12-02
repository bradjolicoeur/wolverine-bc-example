using CoreBanking.ServiceDefaults;
using Wolverine;

namespace CoreBanking.Accounts.Api.Messaging;

public static class PartyEligibilityContext
{
    public static void Validate(string tenantId, Guid partyId, int contractVersion, Guid correlationId,
        DateTimeOffset decidedAt, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (contractVersion != 1 || partyId == Guid.Empty || correlationId == Guid.Empty || decidedAt == default ||
            envelope.TenantId != tenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != tenantId ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenant, issuer) ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) || actor != envelope.UserName ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "human" ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "party-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Party.Api" || envelope.Source != publisher)
            throw new InvalidOperationException("Untrusted party eligibility tenant, publisher or actor context.");
    }
}
