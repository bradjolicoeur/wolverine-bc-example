using System.Security.Claims;
using CoreBanking.ServiceDefaults;
using Xunit;

namespace CoreBanking.Tests;

public sealed class BankTenantRegistryTests
{
    private const string Issuer = "http://localhost:18080/realms/demobank";
    private readonly BankTenantRegistry _registry = new(Issuer);

    [Fact]
    public void AllowsOnlyAuthenticatedSubjectsFromTheCanonicalTenantIssuer()
    {
        var principal = Principal(
            ("sub", "demo-subject"),
            ("tenant_id", BankTenantRegistry.DemoBank),
            ("iss", Issuer));

        Assert.True(_registry.Allows(principal));
    }

    [Theory]
    [InlineData("other-bank", "http://localhost:18080/realms/demobank")]
    [InlineData("demobank", "http://attacker.invalid/realms/demobank")]
    public void RejectsUnmappedTenantOrIssuer(string tenant, string issuer)
    {
        var principal = Principal(("sub", "demo-subject"), ("tenant_id", tenant), ("iss", issuer));

        Assert.False(_registry.Allows(principal));
    }

    [Fact]
    public void RejectsMissingSubjectOrUnauthenticatedIdentity()
    {
        var noSubject = Principal(("tenant_id", BankTenantRegistry.DemoBank), ("iss", Issuer));
        var unauthenticated = Principal(
            new[]
            {
                ("sub", "demo-subject"),
                ("tenant_id", BankTenantRegistry.DemoBank),
                ("iss", Issuer)
            },
            authenticated: false);

        Assert.False(_registry.Allows(noSubject));
        Assert.False(_registry.Allows(unauthenticated));
    }

    private static ClaimsPrincipal Principal(
        params (string Type, string Value)[] claims) => Principal(claims, authenticated: true);

    private static ClaimsPrincipal Principal(
        (string Type, string Value)[] claims,
        bool authenticated)
    {
        var identity = new ClaimsIdentity(claims.Select(claim => new Claim(claim.Type, claim.Value)),
            authenticated ? "test" : null,
            ClaimTypes.Name,
            "roles");
        if (authenticated)
        {
            identity.AddClaim(new Claim(ClaimTypes.Name, "teller1"));
        }
        return new ClaimsPrincipal(identity);
    }
}
