using CoreBanking.Party.Api.Domain;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public sealed record UpdatePartyProfileRequest(PartyProfileData? Profile)
{
    public override string ToString() => nameof(UpdatePartyProfileRequest);
}

public static class UpdatePartyProfileEndpoint
{
    public static IResult Before(UpdatePartyProfileRequest request)
    {
        var errors = request.Profile is null
            ? new Dictionary<string, string[]> { ["profile"] = ["A complete profile is required."] }
            : PartyProfileRules.Validate(request.Profile);
        return errors.Count == 0 ? WolverineContinue.Result() : Results.ValidationProblem(errors);
    }

    [WolverinePut("/api/tenants/{tenantId}/parties/{partyId}/profile")]
    [Authorize(Policy = BankAuthentication.Policies.PartyWrite)]
    public static async Task<IResult> Put(Guid partyId, UpdatePartyProfileRequest request,
        IDocumentSession session, CancellationToken cancellationToken)
    {
        var party = await session.Events.AggregateStreamAsync<Domain.Party>(partyId, token: cancellationToken);
        if (party is null) return Results.NotFound();
        var document = new PartyProfile { Id = partyId, Profile = request.Profile! };
        session.Store(document);
        return Results.Ok(GetPartyProfileResponse.From(document));
    }
}
