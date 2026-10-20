using System.Security.Claims;
using CoreBanking.ServiceDefaults;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CoreBanking.Tests;

public sealed class TenantProvisioningTests
{
    [Fact]
    public void RealmNameIsNotAssumedToBeTheCanonicalTenantId()
    {
        var bank = BankTenantRegistry.DevelopmentBanks[1] with
        {
            Realm = "harbor-members",
            Issuer = "http://localhost:18080/realms/harbor-members"
        };
        var registry = new BankTenantRegistry([bank]);
        var user = Principal(bank.Issuer, bank.TenantId);

        Assert.Equal("harborcu", registry.ResolveTenant(user));
        Assert.False(registry.IsKnown("harbor-members", bank.Issuer));
    }

    [Theory]
    [InlineData("harborcu", "http://localhost:18080/realms/demobank")]
    [InlineData("demobank", "http://localhost:18080/realms/harborcu")]
    [InlineData("unknown-bank", "http://localhost:18080/realms/demobank")]
    [InlineData("demobank", "http://localhost:18080/realms/retired")]
    public void CanonicalResolutionRejectsUnknownOrConflictingRealmTenant(string tenant, string issuer)
    {
        var registry = new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks);
        var user = Principal(issuer, tenant);

        Assert.Null(registry.ResolveTenant(user));
        Assert.False(registry.Allows(user));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("swapped")]
    [InlineData("cross-context")]
    public void DatabaseRegistryRejectsIncompleteOrWrongDatabaseMappings(string failure)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:accounts-demobank"] = "Host=localhost;Database=accounts-demobank",
            ["ConnectionStrings:accounts-harborcu"] = failure switch
            {
                "missing" => null,
                "swapped" => "Host=localhost;Database=accounts-demobank",
                _ => "Host=localhost;Database=finance-harborcu"
            }
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var registry = new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks);

        Assert.Throws<InvalidOperationException>(() =>
            new TenantDatabaseRegistry(configuration, registry, BankContext.Accounts));
    }

    [Fact]
    public void ProductsDatabaseRegistryUsesDedicatedTenantDatabases()
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:products-demobank"] = "Host=localhost;Database=products-demobank",
            ["ConnectionStrings:products-harborcu"] = "Host=localhost;Database=products-harborcu"
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var registry = new TenantDatabaseRegistry(configuration,
            new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks), BankContext.Products);

        Assert.Equal(new[] { "products-demobank", "products-harborcu" },
            registry.All.Select(database => database.ConnectionName));
    }

    [Fact]
    public void DuplicateOrPartiallyProvisionedBankEntriesFailClosed()
    {
        var bank = BankTenantRegistry.DevelopmentBanks[0];
        Assert.Throws<InvalidOperationException>(() => new BankTenantRegistry([bank, bank]));
        Assert.Throws<InvalidOperationException>(() =>
            new BankTenantRegistry([bank with { FinanceConnectionName = "finance-harborcu" }]));
        Assert.Throws<InvalidOperationException>(() =>
            new BankTenantRegistry([bank with { ServiceClientId = "" }]));
    }

    private static ClaimsPrincipal Principal(string issuer, string tenant) => new(new ClaimsIdentity(
        [new Claim("iss", issuer), new Claim("tenant_id", tenant),
            new Claim("sub", "synthetic-subject"), new Claim(ClaimTypes.Name, "synthetic-teller")], "test"));
}
