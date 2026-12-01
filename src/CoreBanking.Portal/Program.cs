using System.Security.Claims;
using System.Text.Json;
using CoreBanking.Portal;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
var configuredTenants = builder.Configuration.GetSection("BankTenants").Get<BankTenant[]>();
var tenants = new BankTenantRegistry(configuredTenants ?? BankTenantRegistry.DevelopmentBanks);
builder.Services.AddSingleton(tenants);
var useDevelopmentHttpCookies = builder.Environment.IsDevelopment() &&
                                builder.Configuration.GetValue<bool>("Portal:UseDevelopmentHttp");

var clientRoot = Path.Combine(builder.Environment.ContentRootPath, "ClientApp", "dist");
var clientFiles = new PhysicalFileProvider(clientRoot);
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSingleton<DistributedCacheTicketStore>();
builder.Services.AddSingleton<ITicketStore>(services => services.GetRequiredService<DistributedCacheTicketStore>());
builder.Services.AddOptions<CookieAuthenticationOptions>(PortalAuthentication.CookieScheme)
    .Configure<ITicketStore>((options, ticketStore) => options.SessionStore = ticketStore);
builder.Services.AddServiceDiscovery();
builder.Services.AddHttpClient("party-api", client =>
    {
        client.BaseAddress = new Uri("http://party-api");
        client.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .AddServiceDiscovery();
builder.Services.AddHttpClient("products-api", client =>
    {
        client.BaseAddress = new Uri("http://products-service");
        client.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .AddServiceDiscovery();
builder.Services.AddHttpClient("accounts-api", client =>
    {
        client.BaseAddress = new Uri("http://accounts-api");
        client.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .AddServiceDiscovery();
builder.Services.AddHttpClient("finance-api", client =>
    {
        client.BaseAddress = new Uri("http://finance-service");
        client.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .AddServiceDiscovery();
builder.Services.AddHttpClient("accruals-api", client =>
    {
        client.BaseAddress = new Uri("http://accruals-service");
        client.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .AddServiceDiscovery();

const string cookieScheme = PortalAuthentication.CookieScheme;
const string portalClientId = "core-banking-portal";
builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = cookieScheme;
        options.DefaultSignInScheme = cookieScheme;
        options.DefaultChallengeScheme = cookieScheme;
    })
    .AddCookie(cookieScheme, options =>
    {
        options.Cookie.Name = useDevelopmentHttpCookies
            ? "corebanking.portal.dev"
            : "__Host-corebanking.portal";
        options.Cookie.Path = "/";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = useDevelopmentHttpCookies
            ? CookieSecurePolicy.None
            : CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/bff"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });

foreach (var bank in tenants.All)
{
    builder.Services.AddAuthentication()
        .AddOpenIdConnect(bank.Realm, options =>
        {
            options.SignInScheme = cookieScheme;
            options.Authority = bank.Issuer;
            options.ClientId = portalClientId;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.ResponseMode = OpenIdConnectResponseMode.FormPost;
            options.UsePkce = true;
            options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
            options.CallbackPath = $"/signin-oidc/{bank.Realm}";
            options.SignedOutCallbackPath = $"/signout-callback/{bank.Realm}";
            options.SignedOutRedirectUri = "/";
            options.SaveTokens = true;
            options.MapInboundClaims = false;
            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = bank.Issuer,
                ValidateAudience = true,
                ValidAudience = portalClientId,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ClockSkew = TimeSpan.Zero,
                NameClaimType = "preferred_username",
                RoleClaimType = "roles"
            };
            options.Events.OnTokenValidated = context =>
            {
                if (!PortalIdentity.ValidateAndNormalize(context.Principal, context.SecurityToken.Issuer, bank))
                    context.Fail("The signed-in identity does not match the selected provisioned bank.");
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToIdentityProviderForSignOut = context =>
            {
                // Use RP-initiated logout with confirmation, not a token in the redirect URL.
                context.ProtocolMessage.IdTokenHint = null;
                context.ProtocolMessage.ClientId = portalClientId;
                return Task.CompletedTask;
            };
        });
}

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(PortalAuthentication.StaffPolicy, policy =>
        policy.RequireAuthenticatedUser()
            .RequireRole(PortalAuthentication.StaffRoles)
            .RequireAssertion(context => PortalIdentity.ResolveTenant(context.User, tenants) is not null));
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = useDevelopmentHttpCookies
        ? "corebanking.csrf.dev"
        : "__Host-corebanking.csrf";
    options.Cookie.Path = "/";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = useDevelopmentHttpCookies
        ? CookieSecurePolicy.None
        : CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddSingleton<IAntiforgeryAdditionalDataProvider, PortalCsrfSessionBinding>();

var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; base-uri 'self'; form-action 'self' " +
        string.Join(" ", tenants.All.Select(bank => $"{bank.Issuer.TrimEnd('/')}/protocol/openid-connect/logout")) +
        "; frame-ancestors 'none'";
    if (context.Request.Path.StartsWithSegments("/bff"))
        context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapGet("/auth/login/{realm}", (string realm) =>
{
    if (!tenants.All.Any(bank => bank.Realm == realm))
        return Results.NotFound();

    return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [realm]);
}).AllowAnonymous();

var bff = app.MapGroup("/bff").RequireAuthorization(PortalAuthentication.StaffPolicy);
bff.MapProcessRoutes(tenants, app.Environment);
bff.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
{
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new { requestToken = tokens.RequestToken });
});
bff.MapGet("/session", async (HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await PortalHttp.HasValidAccessTokenAsync(context)) return Results.Unauthorized();
    var tenantId = PortalIdentity.ResolveTenant(context.User, tenants);
    if (tenantId is null) return Results.Forbid();
    var bank = tenants.FindByTenant(tenantId)!;
    var roles = context.User.FindAll("roles").Select(claim => claim.Value)
        .Where(PortalAuthentication.KnownRoles.Contains).Distinct(StringComparer.Ordinal).ToArray();
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new
    {
        user = context.User.Identity?.Name,
        bank = bank.TenantId == BankTenantRegistry.DemoBank ? "Demo Bank" : "Harbor Credit Union",
        tenantId,
        role = roles.FirstOrDefault(PortalAuthentication.StaffRoles.Contains) ?? "customer",
        roles,
        csrfToken = tokens.RequestToken,
        capabilities = new { monthEnd = app.Environment.IsDevelopment() }
    });
});

bff.MapGet("/parties", async (
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (!PortalReadRoutes.TryBuildPartyListQuery(context.Request, out var query))
        return Results.BadRequest(new { error = "Invalid party directory query." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("party-api"), "party-api", context, tenant, HttpMethod.Get,
        $"/api/tenants/{tenant}/parties?{query}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/parties/{partyId:guid}/summary", async (
    Guid partyId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (partyId == Guid.Empty || !PortalReadRoutes.HasNoQuery(context.Request))
        return Results.BadRequest(new { error = "A non-empty partyId and no tenant/query overrides are allowed." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("party-api"), "party-api", context, tenant, HttpMethod.Get,
        $"/api/tenants/{tenant}/parties/{partyId:D}/summary", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/parties/{partyId:guid}/accounts", async (
    Guid partyId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (partyId == Guid.Empty || !PortalReadRoutes.TryBuildAccountDirectoryQuery(context.Request, out var query))
        return Results.BadRequest(new { error = "Invalid Party account directory query." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalReadRoutes.ForwardAccountsByPartyAsync(
        clients.CreateClient("accounts-api"),
        clients.CreateClient("party-api"),
        context, tenant, partyId, query, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/accounts", async (
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (!PortalReadRoutes.TryBuildAccountDirectoryQuery(context.Request, out var query))
        return Results.BadRequest(new { error = "Invalid account browse query." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalReadRoutes.ForwardAccountBrowseAsync(
        clients.CreateClient("accounts-api"), clients.CreateClient("party-api"),
        context, tenant, query, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/products/catalog", async (
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (!PortalReadRoutes.TryBuildProductCatalogQuery(context.Request, out var query))
        return Results.BadRequest(new { error = "Invalid product catalog query." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("products-api"), "products-api", context, tenant, HttpMethod.Get,
        $"/api/tenants/{tenant}/products/catalog?{query}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/finance/accounts/{accountId:guid}/statements", async (
    Guid accountId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (accountId == Guid.Empty || !PortalReadRoutes.TryBuildStatementCollectionQuery(context.Request, out var query))
        return Results.BadRequest(new { error = "Invalid statement collection query." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("finance-api"), "finance-api", context, tenant, HttpMethod.Get,
        $"/api/finance/accounts/{accountId:D}/statements?{query}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops", "auditor"));

bff.MapGet("/finance/periods/{periodId:guid}", async (
    Guid periodId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (periodId == Guid.Empty || !PortalReadRoutes.HasNoQuery(context.Request))
        return Results.BadRequest(new { error = "A non-empty periodId and no tenant/query overrides are allowed." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("finance-api"), "finance-api", context, tenant, HttpMethod.Get,
        $"/api/finance/periods/{periodId:D}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops", "auditor"));

bff.MapGet("/finance/periods/{periodId:guid}/readiness", async (
    Guid periodId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (periodId == Guid.Empty || !PortalReadRoutes.TryBuildPeriodReadinessQuery(context.Request, out var query))
        return Results.BadRequest(new { error = "Invalid accounting period readiness query." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("finance-api"), "finance-api", context, tenant, HttpMethod.Get,
        $"/api/finance/periods/{periodId:D}/readiness?{query}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops", "auditor"));

bff.MapGet("/accruals/accounts/{accountId:guid}/input-status", async (
    Guid accountId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (accountId == Guid.Empty || !PortalReadRoutes.TryBuildAccrualInputEvidenceQuery(context.Request, out var query))
        return Results.BadRequest(new { error = "Invalid Accruals input evidence query." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("accruals-api"), "accruals-api", context, tenant, HttpMethod.Get,
        $"/api/tenants/{tenant}/accruals/accounts/{accountId:D}/input-status?{query}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops"));

bff.MapPost("/party/onboard", async (
    OnboardPartyRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var csrfError = await PortalHttp.ValidateCsrf(context, antiforgery);
    if (csrfError is not null) return csrfError;
    if (request.PartyId == Guid.Empty || string.IsNullOrWhiteSpace(request.SyntheticName) ||
        string.IsNullOrWhiteSpace(request.SyntheticDocument))
        return Results.BadRequest(new { error = "Provide a customer name and document reference; Party validates the input." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    var key = PortalHttp.ReadIdempotencyKey(context.Request);
    if (key.Invalid) return Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 printable ASCII characters." });
    var json = JsonSerializer.Serialize(new
    {
        syntheticName = request.SyntheticName,
        syntheticDocument = request.SyntheticDocument,
        partyId = request.PartyId
    }, PortalJson.Options);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("party-api"), "party-api", context, tenant,
        HttpMethod.Post, $"/api/tenants/{tenant}/parties", json, key.Value, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service"));

bff.MapGet("/party/{partyId:guid}/onboarding", async (
    Guid partyId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("party-api"), "party-api", context, tenant,
        HttpMethod.Get, $"/api/tenants/{tenant}/parties/{partyId:D}/onboarding", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "auditor"));

bff.MapPost("/products", async (
    DraftProductRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var csrfError = await PortalHttp.ValidateCsrf(context, antiforgery);
    if (csrfError is not null) return csrfError;
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 120)
        return Results.BadRequest(new { error = "Product name is required and must be at most 120 characters." });
    if (request.ProductType is not ("Checking" or "Savings") ||
        request.FriendlyCode is not { Length: >= 2 and <= 20 } ||
        !request.FriendlyCode.All(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-'))
        return Results.BadRequest(new { error = "ProductType must be Checking or Savings and FriendlyCode must be 2–20 uppercase letters, digits or hyphens." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    var key = PortalHttp.ReadIdempotencyKey(context.Request);
    if (key.Invalid) return Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 printable ASCII characters." });
    var json = JsonSerializer.Serialize(request, PortalJson.Options);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("products-api"), "products-api", context, tenant,
        HttpMethod.Post, $"/api/tenants/{tenant}/products", json, key.Value, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops"));

bff.MapPost("/products/{productId:guid}/versions", async (
    Guid productId,
    ProductTermsRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var csrfError = await PortalHttp.ValidateCsrf(context, antiforgery);
    if (csrfError is not null) return csrfError;
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    var json = JsonSerializer.Serialize(request, PortalJson.Options);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("products-api"), "products-api", context, tenant,
        HttpMethod.Post, $"/api/tenants/{tenant}/products/{productId:D}/versions", json, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops"));

bff.MapGet("/products/{productId:guid}", async (
    Guid productId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("products-api"), "products-api", context, tenant,
        HttpMethod.Get, $"/api/tenants/{tenant}/products/{productId:D}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops", "teller", "customer-service", "auditor"));

bff.MapPost("/products/{productId:guid}/versions/{productVersion:int}/publish", async (
    Guid productId,
    int productVersion,
    HttpContext context,
    IAntiforgery antiforgery,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var csrfError = await PortalHttp.ValidateCsrf(context, antiforgery);
    if (csrfError is not null) return csrfError;
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("products-api"), "products-api", context, tenant, HttpMethod.Post,
        $"/api/tenants/{tenant}/products/{productId:D}/versions/{productVersion}/publish",
        null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops"));

bff.MapGet("/products", async (
    string asOf,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (!DateOnly.TryParseExact(asOf, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _))
        return Results.BadRequest(new { error = "Supply an explicit asOf bank business date in yyyy-MM-dd format." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("products-api"), "products-api", context, tenant,
        HttpMethod.Get, $"/api/tenants/{tenant}/products?asOf={Uri.EscapeDataString(asOf)}",
        null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops", "teller", "customer-service", "auditor"));

bff.MapPost("/accounts", async (
    OpenAccountRequest request,
    HttpContext context,
    IAntiforgery antiforgery,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var csrfError = await PortalHttp.ValidateCsrf(context, antiforgery);
    if (csrfError is not null) return csrfError;
    var key = PortalHttp.ReadIdempotencyKey(context.Request);
    if (key.Invalid || key.Value is null)
        return Results.BadRequest(new { error = "Exactly one stable Idempotency-Key containing 1–128 printable ASCII characters is required." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("accounts-api"), "accounts-api", context, tenant,
        HttpMethod.Post, "/api/accounts",
        JsonSerializer.Serialize(request, PortalJson.Options), key.Value, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller"));

bff.MapGet("/accounts/{accountId:guid}", async (
    Guid accountId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("accounts-api"), "accounts-api", context, tenant,
        HttpMethod.Get, $"/api/accounts/{accountId:D}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/accounts/{accountId:guid}/balance", async (
    Guid accountId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("accounts-api"), "accounts-api", context, tenant,
        HttpMethod.Get, $"/api/accounts/{accountId:D}/balance", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/accounts/{accountId:guid}/transactions", async (
    Guid accountId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("accounts-api"), "accounts-api", context, tenant,
        HttpMethod.Get, $"/api/accounts/{accountId:D}/transactions", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("teller", "customer-service", "ops", "auditor"));

bff.MapGet("/finance/trial-balance", async (
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (!PortalReadRoutes.HasNoQuery(context.Request))
        return Results.BadRequest(new { error = "Tenant selection is derived from the signed-in session." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("finance-api"), "finance-api", context, tenant,
        HttpMethod.Get, "/api/finance/trial-balance", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops", "auditor"));

bff.MapGet("/finance/accounts/{accountId:guid}/statements/{statementId:guid}", async (
    Guid accountId,
    Guid statementId,
    HttpContext context,
    IHttpClientFactory clients,
    CancellationToken cancellationToken) =>
{
    if (accountId == Guid.Empty || statementId == Guid.Empty || !PortalReadRoutes.HasNoQuery(context.Request))
        return Results.BadRequest(new { error = "Tenant selection is derived from the signed-in session." });
    var tenant = PortalIdentity.RequireTenant(context.User, tenants);
    return await PortalHttp.ForwardAsync(
        clients.CreateClient("finance-api"), "finance-api", context, tenant,
        HttpMethod.Get, $"/api/finance/accounts/{accountId:D}/statements/{statementId:D}", null, null, cancellationToken);
})
    .RequireAuthorization(policy => policy.RequireRole("ops", "auditor"));

app.MapPost("/auth/logout", async (HttpContext context, IAntiforgery antiforgery) =>
{
    var csrfError = await PortalHttp.ValidateCsrf(context, antiforgery);
    if (csrfError is not null) return csrfError;
    var tenantId = PortalIdentity.ResolveTenant(context.User, tenants);
    var bank = tenants.FindByTenant(tenantId);
    var schemes = bank is null ? new[] { cookieScheme } : new[] { cookieScheme, bank.Realm };
    return Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }, schemes);
}).RequireAuthorization(PortalAuthentication.StaffPolicy);

app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = clientFiles });
app.UseStaticFiles(new StaticFileOptions { FileProvider = clientFiles });
app.MapFallback("/bff/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = clientFiles }).AllowAnonymous();
app.Run();

public partial class Program { }
