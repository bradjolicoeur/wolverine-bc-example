using System.Text.Json;
using CoreBanking.ServiceDefaults;
using Xunit;

namespace CoreBanking.Tests;

public sealed class PartyRealmFixtureTests
{
    [Fact]
    public void RealmFixturesValidateAndCustomerClaimsUseTheDeterministicPartyIds()
    {
        BankRealmFixtures.Validate(AppContext.BaseDirectory,
            new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks));

        AssertCustomerPartyId("demobank", "customer1", "11111111-1111-1111-1111-111111111111");
        AssertCustomerPartyId("harborcu", "customer2", "22222222-2222-2222-2222-222222222222");
    }

    private static void AssertCustomerPartyId(string realmName, string username, string expectedPartyId)
    {
        using var realm = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, $"{realmName}-realm.json")));
        var customer = realm.RootElement.GetProperty("users").EnumerateArray()
            .Single(user => user.GetProperty("username").GetString() == username);
        Assert.Equal(expectedPartyId,
            customer.GetProperty("attributes").GetProperty("party_id")[0].GetString());
    }
}
