using System.Security.Claims;

namespace CoreBanking.ServiceDefaults;

/// <summary>Provisioned demo-bank registry; never derives database names from untrusted claims.</summary>
public sealed class BankTenantRegistry(string demoBankIssuer)
{
    public const string DemoBank = "demobank";

    public bool IsKnown(string? tenantId, string? issuer) =>
        tenantId == DemoBank && issuer == demoBankIssuer;

    public bool Allows(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true &&
        IsKnown(user.FindFirst("tenant_id")?.Value, user.FindFirst("iss")?.Value) &&
        !string.IsNullOrWhiteSpace(user.FindFirst("sub")?.Value) &&
        !string.IsNullOrWhiteSpace(user.Identity.Name);
}
