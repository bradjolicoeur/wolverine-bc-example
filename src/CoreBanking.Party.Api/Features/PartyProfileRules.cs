using System.Text.RegularExpressions;
using CoreBanking.Party.Api.Domain;

namespace CoreBanking.Party.Api.Features;

internal static class PartyProfileRules
{
    public static Dictionary<string, string[]> Validate(PartyProfileData profile)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string message) => errors[$"profile.{field}"] = [message];
        if (profile.Kind is not ("person" or "organization"))
            Error("kind", "Kind must be person or organization.");
        if (!Text(profile.LegalName, 200))
            Error("legalName", "A nonblank legal name of at most 200 characters, without control characters, is required.");
        if (!OptionalText(profile.PreferredName, 200) || profile.Kind != "person" && profile.PreferredName is not null)
            Error("preferredName", "Preferred name is optional, at most 200 characters, and person-only.");
        if (!OptionalText(profile.TradingName, 200) || profile.Kind != "organization" && profile.TradingName is not null)
            Error("tradingName", "Trading name is optional, at most 200 characters, and organization-only.");
        if (profile.Addresses?.Length > 10) Error("addresses", "At most 10 addresses are supported.");
        foreach (var address in profile.Addresses ?? [])
            if (address is null || address.Type is not ("residential" or "mailing" or "registered" or "business") ||
                !Text(address.Line1, 200) || !OptionalText(address.Line2, 200) || !Text(address.City, 100) ||
                !Country(address.Country) || !OptionalText(address.Region, 100) || !OptionalText(address.PostalCode, 20))
                Error("addresses", "Addresses require a supported type, line1, city and uppercase two-letter country; fields must be bounded and nonblank.");
        if (profile.Contacts?.Length > 10) Error("contacts", "At most 10 contacts are supported.");
        foreach (var contact in profile.Contacts ?? [])
            if (contact is null || !Text(contact.Value, 254) || contact.Type switch
                {
                    "email" => !Regex.IsMatch(contact.Value, @"^[A-Za-z0-9._%+-]+@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+$", RegexOptions.CultureInvariant),
                    "phone" => !Regex.IsMatch(contact.Value, @"^(?:\+?[0-9][0-9 ().-]{2,30}[0-9]|SYNTH-PHONE-[A-Z0-9]{8})$", RegexOptions.CultureInvariant),
                    _ => true
                })
                Error("contacts", "Contacts require a supported type and a valid email address or phone number.");
        if (profile.TaxIdentifiers?.Length > 5) Error("taxIdentifiers", "At most 5 tax identifiers are supported.");
        var identities = new HashSet<(string, string)>();
        foreach (var tax in profile.TaxIdentifiers ?? [])
        {
            if (tax is null)
            {
                Error("taxIdentifiers", "Tax identifiers cannot contain null entries.");
                continue;
            }
            var supported = (profile.Kind, tax.Country, tax.Type) switch
            {
                ("person", "US", "SSN") or ("person", "CA", "SIN") or ("person", "GB", "NINO") => true,
                ("organization", "US", "EIN") or ("organization", "CA", "BN") or ("organization", "GB", "UTR") => true,
                _ => false
            };
            if (!supported || !Text(tax.Value, 40) ||
                !Regex.IsMatch(tax.Value, @"^[A-Za-z0-9][A-Za-z0-9 -]*$", RegexOptions.CultureInvariant) ||
                !identities.Add((tax.Country!, tax.Type!)))
                Error("taxIdentifiers", "Use a unique supported kind/country/type and a nonblank value of at most 40 letters, digits, spaces or hyphens.");
        }
        return errors;
    }

    private static bool Text(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
    private static bool OptionalText(string? value, int max) => value is null || Text(value, max);
    private static bool Country(string? value) => value is { Length: 2 } && value.All(c => c is >= 'A' and <= 'Z');
}
