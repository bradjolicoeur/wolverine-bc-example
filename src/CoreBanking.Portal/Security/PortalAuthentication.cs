using System.Security.Claims;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace CoreBanking.Portal;

public static class PortalAuthentication
{
    public const string CookieScheme = "PortalCookies";
    public const string StaffPolicy = "PortalStaff";
    public static readonly string[] StaffRoles = ["teller", "customer-service", "ops", "auditor"];
    public static readonly HashSet<string> KnownRoles = ["customer", .. StaffRoles];

    public static bool IsStaff(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true && principal.FindAll("roles")
            .Any(claim => StaffRoles.Contains(claim.Value, StringComparer.Ordinal));
}

public static class PortalIdentity
{
    private const string ValidatedIssuerClaim = "core_banking_issuer";

    public static bool ValidateAndNormalize(ClaimsPrincipal? principal, string issuer, BankTenant bank)
    {
        if (principal?.Identity is not ClaimsIdentity identity ||
            !string.Equals(issuer, bank.Issuer, StringComparison.Ordinal) ||
            principal.FindAll("tenant_id").Count() != 1 ||
            principal.FindFirst("tenant_id")?.Value != bank.TenantId ||
            string.IsNullOrWhiteSpace(principal.FindFirst("sub")?.Value) ||
            string.IsNullOrWhiteSpace(principal.FindFirst("preferred_username")?.Value))
            return false;

        var roles = principal.FindAll("roles").Select(claim => claim.Value)
            .Where(PortalAuthentication.KnownRoles.Contains).Distinct(StringComparer.Ordinal).ToArray();
        if (roles.Length == 0) return false;

        foreach (var claim in identity.FindAll("iss").ToArray()) identity.RemoveClaim(claim);
        foreach (var claim in identity.FindAll(BankTenantRegistry.CanonicalTenantClaim).ToArray())
            identity.RemoveClaim(claim);
        foreach (var claim in identity.FindAll(ValidatedIssuerClaim).ToArray())
            identity.RemoveClaim(claim);
        foreach (var claim in identity.FindAll(PortalCsrfSessionBinding.SessionClaim).ToArray())
            identity.RemoveClaim(claim);
        identity.AddClaim(new Claim(PortalCsrfSessionBinding.SessionClaim, Guid.NewGuid().ToString("D")));
        identity.AddClaim(new Claim(ValidatedIssuerClaim, issuer));
        identity.AddClaim(new Claim(BankTenantRegistry.CanonicalTenantClaim, bank.TenantId));
        return true;
    }

    public static string? ResolveTenant(ClaimsPrincipal principal, BankTenantRegistry tenants)
    {
        if (!PortalAuthentication.IsStaff(principal) ||
            principal.FindAll(ValidatedIssuerClaim).Count() != 1 ||
            principal.FindAll("tenant_id").Count() != 1 ||
            string.IsNullOrWhiteSpace(principal.FindFirst("sub")?.Value) ||
            string.IsNullOrWhiteSpace(principal.Identity?.Name))
            return null;

        var bank = tenants.FindByIssuer(principal.FindFirst(ValidatedIssuerClaim)?.Value);
        if (bank is null || bank.TenantId != principal.FindFirst("tenant_id")?.Value) return null;
        return bank.TenantId;
    }

    public static string RequireTenant(ClaimsPrincipal principal, BankTenantRegistry tenants) =>
        ResolveTenant(principal, tenants) ?? throw new SecurityTokenException("The staff session has no valid provisioned bank identity.");
}
