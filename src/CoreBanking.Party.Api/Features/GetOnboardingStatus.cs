using CoreBanking.Party.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public sealed record GetOnboardingStatusResponse(Guid PartyId, Guid OnboardingCaseId, string State,
    string? ReasonCode, long LastUpdatedVersion, long LastUpdatedPosition);

public static class GetOnboardingStatusEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/parties/{partyId}/onboarding")]
    [Authorize(Policy = BankAuthentication.Policies.PartyRead)]
    public static async Task<IResult> Get(Guid partyId, IQuerySession session, CancellationToken cancellationToken)
    {
        var status = await session.LoadAsync<OnboardingStatus>(partyId, cancellationToken);
        return status is null ? Results.NotFound() : Results.Ok(new GetOnboardingStatusResponse(status.PartyId,
            status.OnboardingCaseId, status.State, status.ReasonCode, status.LastUpdatedVersion, status.LastUpdatedPosition));
    }
}
