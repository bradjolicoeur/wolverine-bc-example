namespace CoreBanking.Party.Api.Domain;

// This mutable document is deliberately not an event or integration contract.
public sealed class PartyProfile
{
    public Guid Id { get; set; }
    public PartyProfileData Profile { get; set; } = null!;
    public override string ToString() => nameof(PartyProfile);
}

public sealed record PartyProfileData(
    string Kind,
    string LegalName,
    string? PreferredName = null,
    string? TradingName = null,
    ProfileAddress[]? Addresses = null,
    ProfileContact[]? Contacts = null,
    ProfileTaxIdentifier[]? TaxIdentifiers = null)
{
    public override string ToString() => nameof(PartyProfileData);
}

public sealed record ProfileAddress(string Type, string Line1, string City, string Country,
    string? Region = null, string? PostalCode = null, string? Line2 = null)
{
    public override string ToString() => nameof(ProfileAddress);
}

public sealed record ProfileContact(string Type, string Value)
{
    public override string ToString() => nameof(ProfileContact);
}

public sealed record ProfileTaxIdentifier(string Type, string Country, string Value)
{
    public override string ToString() => nameof(ProfileTaxIdentifier);
}
