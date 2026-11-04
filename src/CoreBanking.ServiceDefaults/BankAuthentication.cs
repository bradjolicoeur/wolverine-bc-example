using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CoreBanking.ServiceDefaults;

public static class BankAuthentication
{
    public const string Scheme = "bank-realms";

    public static class Policies
    {
        public const string BankTenant = "BankTenant";
        public const string Teller = "Teller";
        public const string Customer = "Customer";
        public const string CustomerService = "CustomerService";
        public const string Operations = "Operations";
        public const string Auditor = "Auditor";
        public const string AccountRead = "AccountRead";
        public const string PartyWrite = "PartyWrite";
        public const string PartyRead = "PartyRead";
        public const string PartyProfileRead = "PartyProfileRead";
        public const string ProductRead = "ProductRead";
        public const string StaffDirectoryRead = "StaffDirectoryRead";
        public const string AccountDirectoryRead = "AccountDirectoryRead";
        public const string FinanceRead = "FinanceRead";
    }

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
                    ClockSkew = TimeSpan.Zero,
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

        builder.Services.AddAuthorization(options => ConfigureAuthorizationPolicies(options, tenants));
        builder.Services.AddHttpClient("bank-realm-discovery", client => client.Timeout = TimeSpan.FromSeconds(30));
    }

    public static void ConfigureAuthorizationPolicies(AuthorizationOptions options, BankTenantRegistry tenants)
    {
        options.DefaultPolicy = CreateBankPolicy(tenants);
        options.AddPolicy(Policies.BankTenant, CreateBankPolicy(tenants));
        options.AddPolicy(Policies.Teller, CreateRolePolicy("teller", tenants));
        options.AddPolicy(Policies.Customer, CreateRolePolicy("customer", tenants));
        options.AddPolicy(Policies.CustomerService, CreateRolePolicy("customer-service", tenants));
        options.AddPolicy(Policies.Operations, CreateRolePolicy("ops", tenants));
        options.AddPolicy(Policies.Auditor, CreateRolePolicy("auditor", tenants));
        options.AddPolicy(Policies.PartyWrite, policy => policy.AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser().RequireRole("teller", "customer-service")
            .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants)));
        options.AddPolicy(Policies.ProductRead, policy => policy.AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser().RequireRole("ops", "teller", "customer-service", "auditor")
            .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants)));
        options.AddPolicy(Policies.PartyRead, policy => policy.AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser().RequireRole("teller", "customer-service", "auditor")
            .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants)));
        options.AddPolicy(Policies.PartyProfileRead, policy => policy.AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser().RequireRole("teller", "customer-service", "auditor", "customer")
            .RequireAssertion(context =>
            {
                var http = context.Resource as HttpContext;
                return AllowsRequest(context.User, http, tenants) &&
                    (!context.User.IsInRole("customer") ||
                     Guid.TryParse(context.User.FindFirst("party_id")?.Value, out var owner) &&
                     http?.Request.RouteValues["partyId"] is { } route &&
                     Guid.TryParse(route.ToString(), out var partyId) && owner == partyId);
            }));
        options.AddPolicy(Policies.AccountRead, policy => policy
            .AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser()
            .RequireRole("customer", "teller", "customer-service", "ops", "auditor")
            .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants)));
        options.AddPolicy(Policies.StaffDirectoryRead, CreateRoleSetPolicy(
            ["teller", "customer-service", "ops", "auditor"], tenants));
        options.AddPolicy(Policies.AccountDirectoryRead, CreateRoleSetPolicy(
            ["teller", "customer-service", "ops", "auditor"], tenants));
        options.AddPolicy(Policies.FinanceRead, CreateRoleSetPolicy(["ops", "auditor"], tenants));
    }

    private static AuthorizationPolicy CreateBankPolicy(BankTenantRegistry tenants) =>
        new AuthorizationPolicyBuilder(Scheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants))
            .Build();
    private static AuthorizationPolicy CreateRolePolicy(string role, BankTenantRegistry tenants) =>
        new AuthorizationPolicyBuilder(Scheme)
            .RequireAuthenticatedUser()
            .RequireRole(role)
            .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants))
            .Build();

    private static AuthorizationPolicy CreateRoleSetPolicy(string[] roles, BankTenantRegistry tenants) =>
        new AuthorizationPolicyBuilder(Scheme)
            .RequireAuthenticatedUser()
            .RequireRole(roles)
            .RequireAssertion(context => AllowsRequest(context.User, context.Resource as HttpContext, tenants))
            .Build();

    private static bool AllowsRequest(ClaimsPrincipal user, HttpContext? http, BankTenantRegistry tenants)
    {
        var tenant = tenants.ResolveTenant(user);
        return tenant is not null && user.FindFirst(BankTenantRegistry.CanonicalTenantClaim)?.Value == tenant &&
            (http?.Request.RouteValues.TryGetValue("tenantId", out var route) != true || route?.ToString() == tenant);
    }
}
