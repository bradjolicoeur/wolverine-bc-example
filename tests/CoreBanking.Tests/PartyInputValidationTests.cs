using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Features;
using CoreBanking.Party.Api.Persistence;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CoreBanking.Tests;

public sealed class PartyInputValidationTests
{
    private static PartyProfileData Profile => new("person", "Ada O'Connor", "Ada",
        Addresses: [new("mailing", "42 Main Street", "Boston", "US", PostalCode: "02108")],
        Contacts: [new("email", "ada@customer.invalid"), new("phone", "+1 (202) 555-0123")],
        TaxIdentifiers: [new("SSN", "US", "123-45-6789")]);

    [Fact]
    public void OrdinaryCustomerInputsPassRegistrationAndProfileReplacementValidation()
    {
        AssertValid(RegisterPartyEndpoint.Before(new("Ada O'Connor", "REF-001", Profile: Profile)));
        AssertValid(UpdatePartyProfileEndpoint.Before(new(Profile)));
        AssertValid(UpdatePartyProfileEndpoint.Before(new(new("organization", "Example Trading Ltd", TradingName: "Example",
            TaxIdentifiers: [new("EIN", "US", "12-3456789")]))));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Ada\nExample")]
    public async Task InvalidNamesRemainRejectedByEndpointAndHandler(string name)
    {
        AssertBadRequest(RegisterPartyEndpoint.Before(new(name, "REF-001")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RegisterPartyHandler.Handle(new(Guid.NewGuid(), name, "REF-001"), null!, null!, CancellationToken.None));
    }

    [Fact]
    public void RequiredIdentifiersAndBoundedRegistrationFieldsRemainEnforced()
    {
        AssertBadRequest(RegisterPartyEndpoint.Before(new("Ada", "REF", Guid.Empty)));
        AssertBadRequest(RegisterPartyEndpoint.Before(new("Ada", "")));
        AssertBadRequest(RegisterPartyEndpoint.Before(new("Ada", "REF\n")));
        AssertBadRequest(RegisterPartyEndpoint.Before(new(new string('a', 129), "REF")));
        AssertBadRequest(RegisterPartyEndpoint.Before(new("Ada", new string('a', 129))));
        AssertValid(RegisterPartyEndpoint.Before(new("李", "1")));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("longName")]
    [InlineData("control")]
    [InlineData("preferred")]
    [InlineData("trading")]
    [InlineData("kind")]
    [InlineData("email")]
    [InlineData("phone")]
    [InlineData("contactType")]
    [InlineData("tax")]
    [InlineData("taxKind")]
    [InlineData("duplicateTax")]
    [InlineData("country")]
    [InlineData("city")]
    public void MeaningfulProfileValidationStillApplies(string failure)
    {
        var invalid = failure switch
        {
            "name" => Profile with { LegalName = " " },
            "longName" => Profile with { LegalName = new string('a', 201) },
            "control" => Profile with { LegalName = "Ada\nExample" },
            "preferred" => Profile with { PreferredName = "" },
            "trading" => Profile with { TradingName = "Organization only" },
            "kind" => Profile with { Kind = "unknown" },
            "email" => Profile with { Contacts = [new("email", "not-an-email")] },
            "phone" => Profile with { Contacts = [new("phone", "not-a-phone")] },
            "contactType" => Profile with { Contacts = [new("fax", "1234567890")] },
            "tax" => Profile with { TaxIdentifiers = [new("SSN", "US", "****6789")] },
            "taxKind" => Profile with { TaxIdentifiers = [new("EIN", "US", "123456789")] },
            "duplicateTax" => Profile with { TaxIdentifiers = [new("SSN", "US", "123456789"), new("SSN", "US", "987654321")] },
            "country" => Profile with { Addresses = [new("mailing", "Main Street", "Boston", "USA")] },
            "city" => Profile with { Addresses = [new("mailing", "Main Street", "", "US")] },
            _ => throw new ArgumentOutOfRangeException(nameof(failure))
        };
        AssertBadRequest(RegisterPartyEndpoint.Before(new("Ada", "REF", Profile: invalid)));
        AssertBadRequest(UpdatePartyProfileEndpoint.Before(new(invalid)));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1234")]
    [InlineData("123-45-6789")]
    public void OrdinaryAndShortTaxIdentifiersRemainValid(string value)
    {
        var profile = Profile with { TaxIdentifiers = [new("SSN", "US", value)] };
        AssertValid(UpdatePartyProfileEndpoint.Before(new(profile)));
    }

    [Theory]
    [InlineData("1", "****", "••")]
    [InlineData("REF-12345", "****2345", "••2345")]
    public void OrdinaryDocumentReferencesAreMaskedWithoutInventingDemoBranding(string reference, string maskedDocument, string maskedReference)
    {
        var entry = PartyDirectoryMaterializer.Create(Guid.NewGuid(), null, "Ada", reference, "Pending", null);
        Assert.Equal(maskedDocument, entry.SyntheticDocumentReference);
        Assert.Equal(maskedReference, entry.MaskedReference);
    }

    private static void AssertValid(IResult result) => Assert.False(result is IStatusCodeHttpResult);
    private static void AssertBadRequest(IResult result) =>
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
}
