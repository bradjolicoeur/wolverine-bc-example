using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using CoreBanking.Portal;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Protocols;
using Microsoft.AspNetCore.WebUtilities;
using System.Text.Encodings.Web;
using Xunit;

namespace CoreBanking.Portal.Tests;

public sealed class PortalSecurityTests : IClassFixture<PortalWebApplicationFactory>
{
    private readonly PortalWebApplicationFactory _factory;

    public PortalSecurityTests(PortalWebApplicationFactory factory) => _factory = factory;

    [Theory]
    [InlineData(BankTenantRegistry.DemoBank)]
    [InlineData(BankTenantRegistry.HarborCreditUnion)]
    public async Task Logout_form_requires_csrf_and_redirects_to_the_validated_issuer_without_tokens(string tenant)
    {
        _factory.State.SetIdentity(tenant, ["teller"]);
        using var client = CreateHttpClient();
        using var get = await client.GetAsync("/auth/logout", TestContext.Current.CancellationToken);
        Assert.NotEqual(HttpStatusCode.Redirect, get.StatusCode);
        using var missing = await client.PostAsync("/auth/logout",
            new FormUrlEncodedContent([]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var invalid = await client.PostAsync("/auth/logout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = "invalid" }),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var response = await client.PostAsync("/auth/logout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = session!.CsrfToken }),
            TestContext.Current.CancellationToken);

        Assert.True(response.StatusCode == HttpStatusCode.Redirect,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var location = response.Headers.Location!;
        var bank = BankTenantRegistry.DevelopmentBanks.Single(bank => bank.TenantId == tenant);
        Assert.StartsWith($"{bank.Issuer}/protocol/openid-connect/logout?", location.AbsoluteUri);
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("core-banking-portal", query["client_id"]);
        Assert.False(query.ContainsKey("id_token_hint"));
        Assert.DoesNotContain("test-access-token", location.AbsoluteUri);
        Assert.EndsWith($"/signout-callback/{bank.Realm}", query["post_logout_redirect_uri"].ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"),
            cookie => cookie.StartsWith("corebanking.portal.dev=;", StringComparison.Ordinal));
        using var callback = await client.GetAsync(
            $"/signout-callback/{bank.Realm}?state={Uri.EscapeDataString(query["state"].ToString())}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/", callback.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Csp_only_allows_configured_logout_endpoints_not_arbitrary_external_form_targets()
    {
        using var client = CreateHttpClient();
        using var response = await client.GetAsync("/", TestContext.Current.CancellationToken);
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("connect-src 'self';", csp);
        var formAction = csp.Split(';').Single(directive => directive.TrimStart().StartsWith("form-action", StringComparison.Ordinal));
        Assert.Equal(" form-action 'self' " + string.Join(" ", BankTenantRegistry.DevelopmentBanks
            .Select(bank => $"{bank.Issuer}/protocol/openid-connect/logout")), formAction);
        Assert.DoesNotContain("*", formAction);
    }

    [Fact]
    public async Task Production_cookie_policies_remain_secure_and_ticket_store_is_named()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("Portal:UseDevelopmentHttp", "true");
            });
        var services = factory.Services;
        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(PortalAuthentication.CookieScheme);
        var antiforgery = services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;

        Assert.NotNull(cookie.SessionStore);
        Assert.Equal("__Host-corebanking.portal", cookie.Cookie.Name);
        Assert.Equal(CookieSecurePolicy.Always, cookie.Cookie.SecurePolicy);
        Assert.Equal("__Host-corebanking.csrf", antiforgery.Cookie.Name);
        Assert.Equal(CookieSecurePolicy.Always, antiforgery.Cookie.SecurePolicy);
        var schemes = await services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        Assert.Contains(schemes, scheme => scheme.Name == PortalAuthentication.CookieScheme);
        Assert.Contains(schemes, scheme => scheme.Name == "demobank");
        Assert.Contains(schemes, scheme => scheme.Name == "harborcu");
    }

    [Fact]
    public async Task Development_http_anonymous_session_returns_unauthorized()
    {
        _factory.State.Authenticated = false;
        using var client = CreateHttpClient();

        using var response = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Development_http_session_cookie_store_and_csrf_mutation_work()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpClient();
        var cookieOptions = _factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(PortalAuthentication.CookieScheme);
        var oidcOptions = _factory.Services
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get("demobank");

        Assert.NotNull(cookieOptions.SessionStore);
        Assert.Equal("corebanking.portal.dev", cookieOptions.Cookie.Name);
        Assert.Equal(CookieSecurePolicy.None, cookieOptions.Cookie.SecurePolicy);
        Assert.Equal(CookieSecurePolicy.Always, oidcOptions.CorrelationCookie.SecurePolicy);
        Assert.Equal(CookieSecurePolicy.Always, oidcOptions.NonceCookie.SecurePolicy);

        using var sessionResponse = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);
        var session = await sessionResponse.Content.ReadFromJsonAsync<SessionResponse>(TestContext.Current.CancellationToken);
        var setCookies = sessionResponse.Headers.GetValues("Set-Cookie").ToArray();

        Assert.Equal(HttpStatusCode.OK, sessionResponse.StatusCode);
        Assert.NotNull(session?.CsrfToken);
        Assert.Contains(setCookies, value => value.StartsWith("corebanking.csrf.dev=", StringComparison.Ordinal));
        Assert.DoesNotContain(setCookies, value =>
            value.StartsWith("corebanking.csrf.dev=", StringComparison.Ordinal) &&
            value.Contains("secure", StringComparison.OrdinalIgnoreCase));

        using var rejectedMutation = await client.PostAsync("/bff/party/onboard",
            new StringContent(
                """{"syntheticName":"SYNTHETIC HTTP CSRF","syntheticDocument":"DEMO-HTTP-CSRF"}""",
                Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, rejectedMutation.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/party/onboard")
        {
            Content = new StringContent(
                """{"syntheticName":"SYNTHETIC HTTP Test","syntheticDocument":"DEMO-HTTP"}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "http-csrf-test-key");

        using var mutationResponse = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, mutationResponse.StatusCode);
        Assert.Single(_factory.Recorder.Requests);
    }

    [Fact]
    public async Task Development_http_mismatched_bank_identity_is_forbidden()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.State.Issuer = BankTenantRegistry.DevelopmentBanks[1].Issuer;
        _factory.Recorder.Clear();
        using var client = CreateHttpClient();

        using var response = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Fact]
    public void Validated_issuer_is_persistable_without_the_original_issuer_claim()
    {
        var bank = BankTenantRegistry.DevelopmentBanks[0];
        var identity = new ClaimsIdentity(
        [
            new Claim("iss", bank.Issuer),
            new Claim("tenant_id", bank.TenantId),
            new Claim("sub", "test-subject"),
            new Claim("preferred_username", "portal-test-user"),
            new Claim("roles", "teller")
        ], "oidc", "preferred_username", "roles");
        var principal = new ClaimsPrincipal(identity);

        Assert.True(PortalIdentity.ValidateAndNormalize(principal, bank.Issuer, bank));
        Assert.Empty(identity.FindAll("iss"));

        Assert.Equal(bank.TenantId,
            PortalIdentity.ResolveTenant(principal, new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks)));
        Assert.Single(identity.FindAll("core_banking_issuer"));
        Assert.Single(identity.FindAll(BankTenantRegistry.CanonicalTenantClaim));
    }

    [Fact]
    public async Task Anonymous_session_is_rejected()
    {
        _factory.State.Authenticated = false;
        using var client = CreateHttpsClient();

        var response = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Customer_role_cannot_enter_staff_portal()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["customer"]);
        using var client = CreateHttpClient();

        var response = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Session_response_does_not_expose_downstream_token()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        using var client = CreateHttpsClient();

        using var response = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("test-access-token", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Expired_access_token_ends_bff_session_requests()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.State.TokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();

        using var response = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
        _factory.State.TokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
    }

    [Fact]
    public async Task Mismatched_issuer_and_tenant_are_denied_before_downstream_call()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.State.Issuer = BankTenantRegistry.DevelopmentBanks[1].Issuer;
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();

        var response = await client.GetAsync("/bff/session", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Fact]
    public async Task Mutation_without_csrf_token_is_rejected()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        using var content = new StringContent(
            """{"syntheticName":"SYNTHETIC Test Person","syntheticDocument":"DEMO-123"}""",
            Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/bff/party/onboard", content, TestContext.Current.CancellationToken);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
            $"Expected a CSRF 400, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Fact]
    public async Task Teller_request_uses_validated_harbor_tenant_and_fixed_party_route()
    {
        _factory.State.SetIdentity(BankTenantRegistry.HarborCreditUnion, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        Assert.NotNull(session?.CsrfToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/party/onboard?tenantId=demobank")
        {
            Content = new StringContent(
                """{"syntheticName":"SYNTHETIC Test Person","syntheticDocument":"DEMO-123"}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "portal-test-key");
        request.Headers.Add("X-Tenant-Id", "demobank");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal(HttpMethod.Post, forwarded.Method);
        Assert.Equal("/api/tenants/harborcu/parties", forwarded.Path);
        Assert.Equal("Bearer", forwarded.AuthorizationScheme);
        Assert.Equal("portal-test-key", forwarded.IdempotencyKey);
    }

    [Fact]
    public async Task Ops_role_cannot_call_party_registration()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/party/onboard")
        {
            Content = new StringContent(
                """{"syntheticName":"SYNTHETIC Test Person","syntheticDocument":"DEMO-123"}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Fact]
    public async Task Teller_cannot_manage_products()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        using var response = await client.PostAsync("/bff/products",
            new StringContent("""{"name":"Synthetic product"}""", Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Fact]
    public async Task Ops_product_draft_uses_fixed_products_route()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/products")
        {
            Content = new StringContent("""{"name":"Synthetic product"}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "product-draft-key");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal("/api/tenants/demobank/products", forwarded.Path);
        Assert.Equal("product-draft-key", forwarded.IdempotencyKey);
    }

    [Fact]
    public async Task Teller_opening_uses_account_api_and_validated_tenant()
    {
        _factory.State.SetIdentity(BankTenantRegistry.HarborCreditUnion, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/accounts?tenantId=demobank")
        {
            Content = new StringContent(
                """{"openingAmount":125.50,"currency":"USD","partyId":"11111111-1111-1111-1111-111111111111","productId":"22222222-2222-2222-2222-222222222222","productVersion":1,"asOf":"2026-11-03"}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "open-account-key");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal(HttpMethod.Post, forwarded.Method);
        Assert.Equal("/api/accounts", forwarded.Path);
        Assert.Equal("open-account-key", forwarded.IdempotencyKey);
        Assert.Equal("Bearer", forwarded.AuthorizationScheme);
    }

    [Fact]
    public async Task Teller_deposit_uses_fixed_account_route_and_requires_csrf_and_key()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "/bff/accounts/11111111-1111-1111-1111-111111111111/deposits?tenantId=harborcu")
        {
            Content = new StringContent(
                """{"amount":25.25,"currency":"USD","businessDate":"2026-11-03"}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "deposit-account-key");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal("/api/accounts/11111111-1111-1111-1111-111111111111/deposits", forwarded.Path);
        Assert.Equal("deposit-account-key", forwarded.IdempotencyKey);
    }

    [Fact]
    public async Task Teller_cannot_read_finance_statement_and_ops_cannot_open_account()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();

        using var statement = await client.GetAsync(
            "/bff/finance/accounts/11111111-1111-1111-1111-111111111111/statements/22222222-2222-2222-2222-222222222222",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, statement.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);

        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        using var account = await client.PostAsync("/bff/accounts",
            new StringContent(
                """{"openingAmount":0,"currency":"USD","partyId":"11111111-1111-1111-1111-111111111111","productId":"22222222-2222-2222-2222-222222222222","asOf":"2026-11-03"}""",
                Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, account.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Fact]
    public async Task Auditor_trial_balance_uses_only_the_validated_identity()
    {
        _factory.State.SetIdentity(BankTenantRegistry.HarborCreditUnion, ["auditor"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();

        using var response = await client.GetAsync("/bff/finance/trial-balance?tenantId=demobank",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal(HttpMethod.Get, forwarded.Method);
        Assert.Equal("/api/finance/trial-balance", forwarded.Path);
        Assert.Equal("Bearer", forwarded.AuthorizationScheme);
    }

    [Fact]
    public async Task Downstream_conflict_status_and_problem_body_are_preserved()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["teller"]);
        _factory.Recorder.Clear();
        _factory.Recorder.StatusCode = HttpStatusCode.Conflict;
        _factory.Recorder.ResponseBody = """{"error":"Party is already registered."}""";
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/party/onboard")
        {
            Content = new StringContent(
                """{"syntheticName":"SYNTHETIC Test Person","syntheticDocument":"DEMO-123"}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "same-body-same-key");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(_factory.Recorder.ResponseBody,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Fixed_forwarder_rejects_unmapped_or_cross_tenant_routes()
    {
        Assert.True(PortalHttp.IsAllowlisted(HttpMethod.Post,
            "/api/tenants/demobank/parties", "demobank"));
        Assert.False(PortalHttp.IsAllowlisted(HttpMethod.Post,
            "/api/tenants/harborcu/parties", "demobank"));
        Assert.False(PortalHttp.IsAllowlisted(HttpMethod.Get,
            "/api/tenants/demobank/parties?all=true", "demobank"));
        Assert.True(PortalHttp.IsAllowlisted(HttpMethod.Get,
            "/api/tenants/demobank/products/00000000-0000-0000-0000-000000000001", "demobank"));
        Assert.False(PortalHttp.IsAllowlisted(HttpMethod.Post,
            "/api/tenants/demobank/products/00000000-0000-0000-0000-000000000001/versions/1/publish/extra",
            "demobank"));
        Assert.True(PortalHttp.IsAllowlisted(HttpMethod.Post, "/api/accounts", "harborcu"));
        Assert.True(PortalHttp.IsAllowlisted(HttpMethod.Post,
            "/api/accounts/00000000-0000-0000-0000-000000000001/deposits", "demobank"));
        Assert.False(PortalHttp.IsAllowlisted(HttpMethod.Get,
            "/api/accounts?all=true", "demobank"));
        Assert.True(PortalHttp.IsAllowlisted(HttpMethod.Get,
            "/api/finance/accounts/00000000-0000-0000-0000-000000000001/statements/00000000-0000-0000-0000-000000000002",
            "demobank"));
        Assert.False(PortalHttp.IsAllowlisted(HttpMethod.Get,
            "/api/finance/accounts/00000000-0000-0000-0000-000000000001/statements/00000000-0000-0000-0000-000000000002?tenantId=harborcu",
            "demobank"));
        Assert.False(PortalHttp.IsAllowlisted(HttpMethod.Delete,
            "/api/accounts/00000000-0000-0000-0000-000000000001", "demobank"));
    }

    private sealed record SessionResponse(string CsrfToken);

    private HttpClient CreateHttpsClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = true
    });

    private HttpClient CreateHttpClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("http://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });
}

public sealed class PortalTestState
{
    public bool Authenticated { get; set; } = true;
    public string TenantId { get; private set; } = BankTenantRegistry.DemoBank;
    public string Issuer { get; set; } = BankTenantRegistry.DevelopmentBanks[0].Issuer;
    public string[] Roles { get; private set; } = ["teller"];
    public DateTimeOffset TokenExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddMinutes(5);

    public void SetIdentity(string tenantId, string[] roles)
    {
        TenantId = tenantId;
        Issuer = BankTenantRegistry.DevelopmentBanks.Single(bank => bank.TenantId == tenantId).Issuer;
        Roles = roles;
        Authenticated = true;
        TokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
    }
}

public sealed class PortalWebApplicationFactory : WebApplicationFactory<Program>
{
    public PortalTestState State { get; } = new();
    public ForwardedRequestRecorder Recorder { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Portal:UseDevelopmentHttp", "true");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(State);
            services.AddSingleton(Recorder);
            services.AddSingleton<RecordingHandler>();
            foreach (var bank in BankTenantRegistry.DevelopmentBanks)
                services.PostConfigure<OpenIdConnectOptions>(bank.Realm, options =>
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration
                    {
                        Issuer = bank.Issuer,
                        EndSessionEndpoint = $"{bank.Issuer}/protocol/openid-connect/logout"
                    }));
            services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "PortalTest";
                    options.DefaultChallengeScheme = "PortalTest";
                    options.DefaultScheme = "PortalTest";
                })
                .AddScheme<AuthenticationSchemeOptions, PortalTestAuthHandler>("PortalTest", _ => { });
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = "PortalTest";
                options.DefaultChallengeScheme = "PortalTest";
                options.DefaultScheme = "PortalTest";
            });
            services.AddHttpClient("party-api")
                .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<RecordingHandler>());
            services.AddHttpClient("products-api")
                .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<RecordingHandler>());
            services.AddHttpClient("accounts-api")
                .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<RecordingHandler>());
            services.AddHttpClient("finance-api")
                .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<RecordingHandler>());
        });
    }
}

public sealed class PortalTestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    PortalTestState state)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!state.Authenticated) return Task.FromResult(AuthenticateResult.NoResult());
        var claims = new List<Claim>
        {
            new("iss", state.Issuer),
            new("tenant_id", state.TenantId),
            new("core_banking_issuer", state.Issuer),
            new(BankTenantRegistry.CanonicalTenantClaim, state.TenantId),
            new("sub", "test-subject"),
            new("preferred_username", "portal-test-user")
        };
        claims.AddRange(state.Roles.Select(role => new Claim("roles", role)));
        var identity = new ClaimsIdentity(claims, Scheme.Name, "preferred_username", "roles");
        var properties = new AuthenticationProperties();
        properties.StoreTokens([
            new AuthenticationToken { Name = "access_token", Value = "test-access-token" },
            new AuthenticationToken { Name = "expires_at", Value = state.TokenExpiresAt.ToString("O") }
        ]);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

public sealed class ForwardedRequestRecorder
{
    private readonly List<ForwardedRequest> _requests = [];
    public IReadOnlyList<ForwardedRequest> Requests => _requests;
    public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.Created;
    public string ResponseBody { get; set; } =
        """{"partyId":"11111111-1111-1111-1111-111111111111","onboardingCaseId":"22222222-2222-2222-2222-222222222222"}""";
    public void Add(ForwardedRequest request) => _requests.Add(request);
    public void Clear()
    {
        _requests.Clear();
        StatusCode = HttpStatusCode.Created;
        ResponseBody = """{"partyId":"11111111-1111-1111-1111-111111111111","onboardingCaseId":"22222222-2222-2222-2222-222222222222"}""";
    }
}

public sealed record ForwardedRequest(HttpMethod Method, string Path, string? AuthorizationScheme, string? IdempotencyKey);

public sealed class RecordingHandler(ForwardedRequestRecorder recorder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        recorder.Add(new ForwardedRequest(
            request.Method,
            request.RequestUri!.PathAndQuery,
            request.Headers.Authorization?.Scheme,
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
        return Task.FromResult(new HttpResponseMessage(recorder.StatusCode)
        {
            Content = new StringContent(recorder.ResponseBody, Encoding.UTF8, "application/json")
        });
    }
}
