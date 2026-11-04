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
        AssertPortalClient("demobank");
        AssertPortalClient("harborcu");
    }

    private static void AssertPortalClient(string realmName)
    {
        using var realm = JsonDocument.Parse(File.ReadAllText(SyntheticTestData.RealmFixturePath(realmName)));
        var client = realm.RootElement.GetProperty("clients").EnumerateArray()
            .Single(candidate => candidate.GetProperty("clientId").GetString() == "core-banking-portal");

        Assert.True(client.GetProperty("publicClient").GetBoolean());
        Assert.True(client.GetProperty("standardFlowEnabled").GetBoolean());
        Assert.False(client.GetProperty("directAccessGrantsEnabled").GetBoolean());
        Assert.Equal("S256", client.GetProperty("attributes")
            .GetProperty("pkce.code.challenge.method").GetString());
        Assert.Contains($"http://localhost:18088/signin-oidc/{realmName}",
            client.GetProperty("redirectUris").EnumerateArray().Select(uri => uri.GetString()));
        Assert.Equal($"http://localhost:18088/signout-callback/{realmName}",
            client.GetProperty("attributes").GetProperty("post.logout.redirect.uris").GetString());
    }

    private static void AssertCustomerPartyId(string realmName, string username, string expectedPartyId)
    {
        using var realm = JsonDocument.Parse(File.ReadAllText(SyntheticTestData.RealmFixturePath(realmName)));
        var customer = realm.RootElement.GetProperty("users").EnumerateArray()
            .Single(user => user.GetProperty("username").GetString() == username);
        Assert.Equal(expectedPartyId,
            customer.GetProperty("attributes").GetProperty("party_id")[0].GetString());
    }
}
