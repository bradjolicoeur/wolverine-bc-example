using CoreBanking.Accounts.Api.Messaging;
using CoreBanking.Party.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public static class PartyIneligibleHandler
{
    public static async Task Handle(PartyIneligibleV1 message, Envelope envelope, IDocumentSession session,
        BankTenantRegistry tenants, CancellationToken cancellationToken)
    {
        PartyEligibilityContext.Validate(message.TenantId, message.PartyId, message.ContractVersion,
            message.CorrelationId, message.IneligibleAt, envelope, tenants);
        if (session.TenantId != message.TenantId) throw new InvalidOperationException("Eligibility session tenant mismatch.");
        var existing = await session.LoadAsync<EligibleParty>(message.PartyId, cancellationToken);
        if (existing is not null && existing.DecisionAt > message.IneligibleAt) return;
        session.Store(new EligibleParty(message.PartyId, false, message.IneligibleAt));
    }
}
