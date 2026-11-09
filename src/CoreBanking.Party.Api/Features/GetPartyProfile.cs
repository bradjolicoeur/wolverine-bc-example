using CoreBanking.Party.Api.Domain;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Party.Api.Features;

public sealed record MaskedTaxIdentifier(string Type, string Country, string MaskedValue);
public sealed record GetPartyProfileResponse(Guid PartyId, string Kind, string LegalName,
    string? PreferredName, string? TradingName, ProfileAddress[] Addresses, ProfileContact[] Contacts,
    MaskedTaxIdentifier[] TaxIdentifiers)
{
    public override string ToString() => nameof(GetPartyProfileResponse);

    internal static GetPartyProfileResponse From(PartyProfile document)
    {
        var profile = document.Profile;
        return new(document.Id, profile.Kind, profile.LegalName, profile.PreferredName, profile.TradingName,
            profile.Addresses ?? [], profile.Contacts ?? [],
            (profile.TaxIdentifiers ?? []).Select(tax =>
                new MaskedTaxIdentifier(tax.Type, tax.Country, Mask(tax))).ToArray());
    }

    private static string Mask(ProfileTaxIdentifier tax)
    {
        var prefix = tax.Value.StartsWith("SYNTH-", StringComparison.Ordinal) ? "SYNTH-" : "";
        return $"{prefix}{tax.Country}-{tax.Type}-****{(tax.Value.Length > 4 ? tax.Value[^4..] : "")}";
    }
}

public static class GetPartyProfileEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/parties/{partyId}/profile")]
    [Authorize(Policy = BankAuthentication.Policies.PartyProfileRead)]
    public static async Task<IResult> Get(Guid partyId, IQuerySession session, CancellationToken cancellationToken)
    {
        var profile = await session.LoadAsync<PartyProfile>(partyId, cancellationToken);
        return profile is null ? Results.NotFound() : Results.Ok(GetPartyProfileResponse.From(profile));
    }
}
