using System.Security.Claims;
using Microsoft.Extensions.Configuration;

namespace CoreBanking.ServiceDefaults;

public sealed record BankTenant(
    string TenantId, string Realm, string Issuer,
    string AccountsConnectionName, string FinanceConnectionName, string ServiceClientId = "finance-jobs")
{
    public string PartyConnectionName => $"party-{TenantId}";
    public string ProductsConnectionName => $"products-{TenantId}";
    public string AccrualsConnectionName => $"accruals-{TenantId}";
}

/// <summary>Provisioned bank allowlist; issuer resolution never derives a tenant from untrusted input.</summary>
public sealed class BankTenantRegistry
{
    public const string DemoBank = "demobank";
    public const string HarborCreditUnion = "harborcu";
    public const string CanonicalTenantClaim = "core_banking_tenant";

    public static IReadOnlyList<BankTenant> DevelopmentBanks { get; } = Array.AsReadOnly(new[]
    {
        new BankTenant(DemoBank, "demobank", "http://localhost:18080/realms/demobank",
            "accounts-demobank", "finance-demobank"),
        new BankTenant(HarborCreditUnion, "harborcu", "http://localhost:18080/realms/harborcu",
            "accounts-harborcu", "finance-harborcu")
    });

    private readonly Dictionary<string, BankTenant> _byIssuer;
    private readonly Dictionary<string, BankTenant> _byTenant;
    public IReadOnlyList<BankTenant> All { get; }

    public BankTenantRegistry(string demoBankIssuer)
        : this([DevelopmentBanks[0] with { Issuer = demoBankIssuer }]) { }

    public BankTenantRegistry(IEnumerable<BankTenant> banks)
    {
        var entries = banks.ToArray();
        if (entries.Length == 0) throw new InvalidOperationException("No provisioned bank tenants configured.");
        foreach (var bank in entries)
        {
            if (string.IsNullOrWhiteSpace(bank.TenantId) ||
                bank.TenantId.Any(character => character is not (>= 'a' and <= 'z') and not (>= '0' and <= '9') and not '-') ||
                string.IsNullOrWhiteSpace(bank.Realm) ||
                !Uri.TryCreate(bank.Issuer, UriKind.Absolute, out var issuer) ||
                issuer.Scheme is not ("http" or "https") ||
                issuer.AbsolutePath != $"/realms/{bank.Realm}" || issuer.Query.Length != 0 || issuer.Fragment.Length != 0 ||
                bank.AccountsConnectionName != $"accounts-{bank.TenantId}" ||
                bank.FinanceConnectionName != $"finance-{bank.TenantId}" ||
                string.IsNullOrWhiteSpace(bank.ServiceClientId))
                throw new InvalidOperationException("Incomplete or inconsistent bank tenant provisioning entry.");
        }
        if (entries.Select(x => x.TenantId).Distinct(StringComparer.Ordinal).Count() != entries.Length ||
            entries.Select(x => x.Issuer).Distinct(StringComparer.Ordinal).Count() != entries.Length ||
            entries.Select(x => x.Realm).Distinct(StringComparer.Ordinal).Count() != entries.Length)
            throw new InvalidOperationException("Bank tenant ids, realms and issuers must be unique.");
        All = Array.AsReadOnly(entries);
        _byIssuer = entries.ToDictionary(x => x.Issuer, StringComparer.Ordinal);
        _byTenant = entries.ToDictionary(x => x.TenantId, StringComparer.Ordinal);
    }

    public static BankTenantRegistry FromConfiguration(IConfiguration configuration) =>
        new(configuration.GetSection("BankTenants").Get<BankTenant[]>()
            ?? throw new InvalidOperationException("Missing BankTenants provisioning configuration."));

    public BankTenant? FindByIssuer(string? issuer) =>
        issuer is not null && _byIssuer.TryGetValue(issuer, out var bank) ? bank : null;

    public BankTenant? FindByTenant(string? tenantId) =>
        tenantId is not null && _byTenant.TryGetValue(tenantId, out var bank) ? bank : null;

    public bool IsKnown(string? tenantId, string? issuer) => FindByIssuer(issuer)?.TenantId == tenantId && tenantId is not null;

    public string? ResolveTenant(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true ||
            user.FindAll("iss").Count() != 1 || user.FindAll("tenant_id").Count() != 1 ||
            string.IsNullOrWhiteSpace(user.FindFirst("sub")?.Value) || string.IsNullOrWhiteSpace(user.Identity.Name))
            return null;
        var bank = FindByIssuer(user.FindFirst("iss")?.Value);
        return bank?.TenantId == user.FindFirst("tenant_id")?.Value ? bank?.TenantId : null;
    }

    public bool Allows(ClaimsPrincipal user) => ResolveTenant(user) is not null;
}
