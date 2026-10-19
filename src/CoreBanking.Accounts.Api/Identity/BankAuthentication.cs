using System.Security.Claims;
using CoreBanking.ServiceDefaults;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CoreBanking.Accounts.Api.Identity;

public static class BankAuthentication
{
    private const string Scheme = "bank-realms";

    public static void AddBankAuthentication(this WebApplicationBuilder builder, BankTenantRegistry tenants)
    {
        var authentication = builder.Services.AddAuthentication(Scheme)
            .AddPolicyScheme(Scheme, "Provisioned bank realms", options =>
            {
                options.ForwardDefaultSelector = context =>
                {
                    var authorization = context.Request.Headers.Authorization.ToString();
                    if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    {
                        var token = authorization[7..].Trim();
                        try
                        {
                            var reader = new JsonWebTokenHandler();
                            if (reader.CanReadToken(token))
                            {
                                // Unvalidated issuer selects only a fixed validator; it grants no identity or tenant.
                                var bank = tenants.FindByIssuer(reader.ReadJsonWebToken(token).Issuer);
                                if (bank is not null) return bank.Realm;
                            }
                        }
                        catch (Exception exception) when (exception is SecurityTokenException or ArgumentException or System.Text.Json.JsonException)
                        {
                            // The fixed fallback validator returns 401 for malformed/unknown tokens.
                        }
                    }
                    return tenants.All[0].Realm;
                };
            });
        foreach (var bank in tenants.All)
        {
            authentication.AddKeycloakJwtBearer("keycloak", bank.Realm, bank.Realm, options =>
            {
                options.Authority = bank.Issuer;
                options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
                options.Audience = "core-banking-api";
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = bank.Issuer,
                    ValidateAudience = true,
                    ValidAudience = "core-banking-api",
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    NameClaimType = "preferred_username",
                    RoleClaimType = "roles"
                };
                options.Events.OnTokenValidated = context =>
                {
                    var user = context.Principal!;
                    foreach (var identity in user.Identities)
                        foreach (var claim in identity.FindAll(BankTenantRegistry.CanonicalTenantClaim).ToArray())
                            identity.RemoveClaim(claim);
                    var tenant = tenants.ResolveTenant(user);
                    if (tenant is not null && user.Identity is ClaimsIdentity authenticated)
                        authenticated.AddClaim(new Claim(BankTenantRegistry.CanonicalTenantClaim, tenant));
                    return Task.CompletedTask;
                };
            });
        }

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("BankTenant", policy => policy
                .AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants)));
            options.AddPolicy("Teller", policy => policy
                .AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser()
                .RequireRole("teller")
                .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants)));
        });
        builder.Services.AddHttpClient("bank-realm-discovery", client => client.Timeout = TimeSpan.FromSeconds(30));
        builder.Services.AddHostedService<BankRealmReadiness>();
    }

    private static bool AllowsRequest(ClaimsPrincipal user, HttpContext? http, BankTenantRegistry tenants)
    {
        var tenant = tenants.ResolveTenant(user);
        return tenant is not null && user.FindFirst(BankTenantRegistry.CanonicalTenantClaim)?.Value == tenant &&
            (http?.Request.RouteValues.TryGetValue("tenantId", out var route) != true || route?.ToString() == tenant);
    }
}
