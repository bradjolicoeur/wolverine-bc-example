using CoreBanking.Party.Api.Domain;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public static class RunSyntheticKycEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/parties/{partyId}/kyc")]
    [Authorize(Policy = BankAuthentication.Policies.PartyWrite)]
    public static async Task<IResult> Post(Guid partyId, IQuerySession session, IMessageContext messages,
        HttpContext http, CancellationToken cancellationToken)
    {
        var party = await session.Events.AggregateStreamAsync<Domain.Party>(partyId, token: cancellationToken);
        if (party is null) return Results.NotFound();
        await messages.PublishAsync(new RunSyntheticKyc(party.OnboardingCaseId),
            RegisterPartyEndpoint.AuditDelivery(http, messages.TenantId!));
        return Results.Accepted();
    }
}
