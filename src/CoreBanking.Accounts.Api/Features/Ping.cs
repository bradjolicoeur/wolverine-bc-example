using System.Security.Claims;
using CoreBanking.ServiceDefaults;

namespace CoreBanking.Accounts.Api.Features;

public record PingResponse(string Service, string Tenant);

public static class PingEndpoint
{
    public static IEndpointConventionBuilder MapPingEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/ping", Get).RequireAuthorization("BankTenant");

    public static IResult Get(ClaimsPrincipal user) => Results.Ok(
        new PingResponse("accounts", user.FindFirst(BankTenantRegistry.CanonicalTenantClaim)!.Value));
}
