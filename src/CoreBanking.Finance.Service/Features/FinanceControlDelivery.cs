using CoreBanking.ServiceDefaults;
using Wolverine;

namespace CoreBanking.Finance.Service.Features;

internal static class FinanceControlDelivery
{
    public static bool TryResolveActor(
        HttpContext http, BankTenantRegistry tenants, string requestedTenant,
        out string actor, out string subject, out string issuer)
    {
        actor = http.User.Identity?.Name ?? string.Empty;
        subject = http.User.FindFirst("sub")?.Value ?? string.Empty;
        issuer = http.User.FindFirst("iss")?.Value ?? string.Empty;
        return tenants.ResolveTenant(http.User) == requestedTenant &&
               tenants.IsKnown(requestedTenant, issuer) &&
               !string.IsNullOrWhiteSpace(actor) &&
               !string.IsNullOrWhiteSpace(subject);
    }

    public static DeliveryOptions For(
        string tenantId, string actor, string subject, string issuer) =>
        new()
        {
            TenantId = tenantId,
            Headers =
            {
                ["actor_kind"] = "human",
                ["actor"] = actor,
                ["actor_id"] = subject,
                ["issuer"] = issuer,
                ["tenant_id"] = tenantId,
                ["publisher"] = "CoreBanking.Finance.Service"
            }
        };
}
