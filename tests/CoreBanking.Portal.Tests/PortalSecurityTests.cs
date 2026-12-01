using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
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
    public async Task Ordinary_customer_input_uses_validated_harbor_tenant_and_fixed_party_route()
    {
        _factory.State.SetIdentity(BankTenantRegistry.HarborCreditUnion, ["teller"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        Assert.NotNull(session?.CsrfToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/party/onboard?tenantId=demobank")
        {
            Content = new StringContent(
                """{"syntheticName":"Ada O'Connor","syntheticDocument":"REF-123"}""",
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
        using var body = JsonDocument.Parse(forwarded.Body!);
        Assert.Equal("Ada O'Connor", body.RootElement.GetProperty("syntheticName").GetString());
        Assert.Equal("REF-123", body.RootElement.GetProperty("syntheticDocument").GetString());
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
        _factory.Recorder.ResponseBody =
            """{"productId":"22222222-2222-2222-2222-222222222222","productVersion":0,"status":201}""";
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/products")
        {
            Content = new StringContent(
                """{"name":"Synthetic product","productType":"Savings","friendlyCode":"SYN-SAVE"}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "product-draft-key");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal("/api/tenants/demobank/products", forwarded.Path);
        Assert.Equal("product-draft-key", forwarded.IdempotencyKey);
        Assert.Equal("Bearer", forwarded.AuthorizationScheme);
        Assert.Equal("test-access-token", forwarded.AccessToken);
        using var body = JsonDocument.Parse(forwarded.Body!);
        Assert.Equal("Synthetic product", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("Savings", body.RootElement.GetProperty("productType").GetString());
        Assert.Equal("SYN-SAVE", body.RootElement.GetProperty("friendlyCode").GetString());
        Assert.Equal("22222222-2222-2222-2222-222222222222",
            (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("productId").GetString());
    }

    [Theory]
    [InlineData("""{"name":"Synthetic product"}""")]
    [InlineData("""{"name":"Synthetic product","productType":"Other","friendlyCode":"SYN-SAVE"}""")]
    [InlineData("""{"name":"Synthetic product","productType":"Savings","friendlyCode":"lower"}""")]
    public async Task Ops_product_draft_rejects_missing_or_invalid_metadata_before_forwarding(string body)
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        var session = await client.GetFromJsonAsync<SessionResponse>("/bff/session", TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/products")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        request.Headers.Add("Idempotency-Key", "invalid-product-draft-key");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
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
            "/bff/accounts/11111111-1111-1111-1111-111111111111/deposits")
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

        using var response = await client.GetAsync("/bff/finance/trial-balance",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal(HttpMethod.Get, forwarded.Method);
        Assert.Equal("/api/finance/trial-balance", forwarded.Path);
        Assert.Equal("finance-api", forwarded.TargetClient);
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
    public async Task Bff_read_routes_map_to_exact_clients_paths_and_canonical_queries()
    {
        const string partyId = "11111111-1111-1111-1111-111111111111";
        const string accountId = "22222222-2222-2222-2222-222222222222";
        const string statementId = "33333333-3333-3333-3333-333333333333";
        const string periodId = "44444444-4444-4444-4444-444444444444";
        const string sourceId = "55555555-5555-5555-5555-555555555555";
        const string secondSourceId = "66666666-6666-6666-6666-666666666666";
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        using var client = CreateHttpsClient();

        _factory.Recorder.Clear();
        using (var response = await client.GetAsync("/bff/parties?query=Jamie%20Doe&eligibility=all&page=2&pageSize=10",
                   TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        }
        AssertForwarded(HttpMethod.Get,
            "/api/tenants/demobank/parties?query=Jamie%20Doe&eligibility=all&page=2&pageSize=10", "party-api");

        _factory.Recorder.Clear();
        using (var response = await client.GetAsync($"/bff/parties/{partyId}/summary",
                   TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertForwarded(HttpMethod.Get, $"/api/tenants/demobank/parties/{partyId}/summary", "party-api");

        _factory.State.SetIdentity(BankTenantRegistry.HarborCreditUnion, ["ops"]);
        _factory.Recorder.Clear();
        _factory.Recorder.SetResponse($"/api/tenants/harborcu/parties/{partyId}/summary", HttpStatusCode.OK,
            System.Text.Json.JsonSerializer.Serialize(new
            {
                partyId,
                displayName = "SYNTHETIC Jamie Doe",
                locality = (object?)null,
                freshness = new { kind = "transactional", checkedAt = "2026-11-04T10:00:00Z" }
            }));
        _factory.Recorder.SetResponse($"/api/tenants/harborcu/parties/{partyId}/accounts?page=2&pageSize=10", HttpStatusCode.OK,
            """{"items":[{"accountId":"22222222-2222-2222-2222-222222222222","accountReference":null,"product":{"name":null,"productType":null,"friendlyCode":null,"metadataRevision":null,"labelStatus":"Pending"}}],"page":2,"pageSize":10,"freshness":{"kind":"transactional","checkedAt":"2026-11-04T10:01:00Z"}}""");
        using (var response = await client.GetAsync($"/bff/parties/{partyId}/accounts?page=2&pageSize=10",
                   TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            var root = json.RootElement;
            Assert.Equal("SYNTHETIC Jamie Doe", root.GetProperty("party").GetProperty("displayName").GetString());
            Assert.Equal("2026-11-04T10:00:00Z",
                root.GetProperty("party").GetProperty("freshness").GetProperty("checkedAt").GetString());
            Assert.Equal("2026-11-04T10:01:00Z",
                root.GetProperty("freshness").GetProperty("checkedAt").GetString());
            var pendingProduct = root.GetProperty("items")[0].GetProperty("product");
            Assert.Equal(JsonValueKind.Null, pendingProduct.GetProperty("name").ValueKind);
            Assert.Equal("Pending", pendingProduct.GetProperty("labelStatus").GetString());
        }
        Assert.Collection(_factory.Recorder.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal($"/api/tenants/harborcu/parties/{partyId}/summary", request.Path);
                Assert.Equal("party-api", request.TargetClient);
                Assert.Equal("test-access-token", request.AccessToken);
            },
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal($"/api/tenants/harborcu/parties/{partyId}/accounts?page=2&pageSize=10", request.Path);
                Assert.Equal("accounts-api", request.TargetClient);
                Assert.Equal("test-access-token", request.AccessToken);
            });

        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        _factory.Recorder.Clear();
        using (var response = await client.GetAsync("/bff/products/catalog?status=retired&query=save&page=3&pageSize=15",
                   TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertForwarded(HttpMethod.Get,
            "/api/tenants/demobank/products/catalog?status=retired&query=save&page=3&pageSize=15", "products-api");

        _factory.Recorder.Clear();
        using (var response = await client.GetAsync($"/bff/finance/accounts/{accountId}/statements?page=2&pageSize=5",
                   TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertForwarded(HttpMethod.Get, $"/api/finance/accounts/{accountId}/statements?page=2&pageSize=5", "finance-api");

        _factory.Recorder.Clear();
        using (var response = await client.GetAsync($"/bff/finance/accounts/{accountId}/statements/{statementId}",
                   TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertForwarded(HttpMethod.Get, $"/api/finance/accounts/{accountId}/statements/{statementId}", "finance-api");

        _factory.Recorder.Clear();
        using (var response = await client.GetAsync($"/bff/finance/periods/{periodId}",
                   TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertForwarded(HttpMethod.Get, $"/api/finance/periods/{periodId}", "finance-api");

        _factory.Recorder.Clear();
        using (var response = await client.GetAsync(
                   $"/bff/finance/periods/{periodId}/readiness?periodStart=2026-10-01&periodEnd=2026-10-31",
                   TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertForwarded(HttpMethod.Get,
            $"/api/finance/periods/{periodId}/readiness?periodStart=2026-10-01&periodEnd=2026-10-31", "finance-api");

        _factory.Recorder.Clear();
        using (var response = await client.GetAsync(
                   $"/bff/accruals/accounts/{accountId}/input-status?businessDate=2026-10-31&sourceEventIds={sourceId}%2C{secondSourceId}",
                   TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertForwarded(HttpMethod.Get,
            $"/api/tenants/demobank/accruals/accounts/{accountId}/input-status?businessDate=2026-10-31&sourceEventIds={sourceId}%2C{secondSourceId}",
            "accruals-api");
    }

    [Fact]
    public async Task Party_account_composition_surfaces_missing_or_failed_summary_without_querying_accounts()
    {
        const string partyId = "11111111-1111-1111-1111-111111111111";
        _factory.State.SetIdentity(BankTenantRegistry.HarborCreditUnion, ["teller"]);
        using var client = CreateHttpsClient();

        _factory.Recorder.Clear();
        _factory.Recorder.SetResponse("/api/tenants/harborcu/parties/" + partyId + "/summary",
            HttpStatusCode.NotFound, """{"error":"Party summary not found"}""");
        using var missing = await client.GetAsync($"/bff/parties/{partyId}/accounts",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("""{"error":"Party summary not found"}""",
            await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("no-store", missing.Headers.CacheControl?.ToString());
        Assert.Equal("party-api", Assert.Single(_factory.Recorder.Requests).TargetClient);

        _factory.Recorder.Clear();
        _factory.Recorder.SetResponse("/api/tenants/harborcu/parties/" + partyId + "/summary",
            HttpStatusCode.ServiceUnavailable, """{"title":"Party database unavailable"}""");
        using var failed = await client.GetAsync($"/bff/parties/{partyId}/accounts",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Contains("Party database unavailable",
            await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Single(_factory.Recorder.Requests);
    }

    [Theory]
    [InlineData("demobank", "teller")]
    [InlineData("harborcu", "customer-service")]
    [InlineData("demobank", "ops")]
    [InlineData("harborcu", "auditor")]
    public async Task Account_browse_composes_bounded_accounts_and_deduplicated_party_summaries(string tenant, string role)
    {
        const string partyId = "11111111-1111-1111-1111-111111111111";
        _factory.State.SetIdentity(tenant, [role]);
        _factory.Recorder.Clear();
        _factory.Recorder.SetResponse($"/api/tenants/{tenant}/accounts?page=2&pageSize=20", HttpStatusCode.OK,
            $$$"""
            {"items":[
              {"account":{"accountId":"22222222-2222-2222-2222-222222222222","partyId":"{{{partyId}}}"},"balance":{"currentBalance":125.5,"currency":"USD"}},
              {"account":{"accountId":"33333333-3333-3333-3333-333333333333","partyId":"{{{partyId}}}"},"balance":null},
              {"account":{"accountId":"44444444-4444-4444-4444-444444444444","partyId":null},"balance":null}
            ],"page":2,"pageSize":20,"totalItems":23,"hasNextPage":false,"freshness":{"kind":"async"}}
            """);
        _factory.Recorder.SetResponse($"/api/tenants/{tenant}/parties/{partyId}/summary", HttpStatusCode.OK,
            $$"""{"partyId":"{{partyId}}","displayName":"SYNTHETIC Customer","eligibility":"Eligible"}""");
        using var client = CreateHttpsClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/bff/accounts?page=2&pageSize=20");
        request.Headers.Add("X-Tenant-Id", tenant == "demobank" ? "harborcu" : "demobank");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(2, result.GetProperty("page").GetInt32());
        var rows = result.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal("SYNTHETIC Customer", rows[0].GetProperty("party").GetProperty("displayName").GetString());
        Assert.Equal(125.5m, rows[0].GetProperty("balance").GetProperty("currentBalance").GetDecimal());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("balance").ValueKind);
        Assert.False(rows[2].TryGetProperty("party", out _));
        Assert.Equal(2, _factory.Recorder.Requests.Count);
        Assert.All(_factory.Recorder.Requests, read =>
        {
            Assert.StartsWith($"/api/tenants/{tenant}/", read.Path);
            Assert.Equal(HttpMethod.Get, read.Method);
            Assert.Equal("Bearer", read.AuthorizationScheme);
        });
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("finance")]
    public async Task Account_browse_denies_nonstaff_before_forwarding(string role)
    {
        _factory.State.SetIdentity("demobank", [role]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();
        using var response = await client.GetAsync("/bff/accounts", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":"Party unavailable"}""", HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound, """{"error":"Party absent"}""", HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK, """{"partyId":"22222222-2222-2222-2222-222222222222","displayName":"Wrong customer"}""", HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.OK, """{"partyId":"11111111-1111-1111-1111-111111111111"}""", HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.OK, "{", HttpStatusCode.BadGateway)]
    public async Task Account_browse_does_not_invent_names_when_party_read_fails(
        HttpStatusCode partyStatus, string body, HttpStatusCode expected)
    {
        const string partyId = "11111111-1111-1111-1111-111111111111";
        _factory.State.SetIdentity("demobank", ["auditor"]);
        _factory.Recorder.Clear();
        _factory.Recorder.SetResponse("/api/tenants/demobank/accounts?page=1&pageSize=20", HttpStatusCode.OK,
            $$"""{"items":[{"account":{"partyId":"{{partyId}}"},"balance":null}]}""");
        _factory.Recorder.SetResponse($"/api/tenants/demobank/parties/{partyId}/summary", partyStatus, body);
        using var client = CreateHttpsClient();
        using var response = await client.GetAsync("/bff/accounts", TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
        Assert.DoesNotContain("Wrong customer", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("/bff/accounts?tenantId=harborcu")]
    [InlineData("/bff/accounts?page=0")]
    [InlineData("/bff/accounts?pageSize=101")]
    [InlineData("/bff/accounts?page=1&page=2")]
    [InlineData("/bff/accounts?pageSize=all")]
    [InlineData("/bff/parties?query=ja&query=jam")]
    [InlineData("/bff/parties?query=ja&unknown=x")]
    [InlineData("/bff/parties?query=ja%26pageSize%3D100")]
    [InlineData("/bff/parties?query=ja%2526pageSize%253D100")]
    [InlineData("/bff/parties?query=ja&page=0")]
    [InlineData("/bff/parties?query=ja&pageSize=101")]
    [InlineData("/bff/parties?query=ja&eligibility=unknown")]
    [InlineData("/bff/parties?query=ja&tenantId=harborcu")]
    [InlineData("/bff/parties/11111111-1111-1111-1111-111111111111/accounts?tenantId=harborcu")]
    [InlineData("/bff/parties/11111111-1111-1111-1111-111111111111/accounts?page=1&page=2")]
    [InlineData("/bff/parties/11111111-1111-1111-1111-111111111111/summary?tenantId=harborcu")]
    [InlineData("/bff/products/catalog?query=ja&tenantId=harborcu")]
    [InlineData("/bff/products/catalog?status=all&status=draft")]
    [InlineData("/bff/finance/accounts/22222222-2222-2222-2222-222222222222/statements?tenantId=harborcu")]
    [InlineData("/bff/finance/periods/44444444-4444-4444-4444-444444444444?tenantId=harborcu")]
    [InlineData("/bff/finance/trial-balance?tenantId=harborcu")]
    [InlineData("/bff/accruals/accounts/22222222-2222-2222-2222-222222222222/input-status?businessDate=2026-10-31&businessDate=2026-10-30")]
    [InlineData("/bff/accruals/accounts/22222222-2222-2222-2222-222222222222/input-status?businessDate=0001-01-01")]
    [InlineData("/bff/finance/periods/44444444-4444-4444-4444-444444444444/readiness?periodStart=2026-10-31&periodEnd=2026-10-01")]
    [InlineData("/bff/accruals/accounts/22222222-2222-2222-2222-222222222222/input-status?businessDate=2026-10-31&sourceEventIds=55555555-5555-5555-5555-555555555555,55555555-5555-5555-5555-555555555555")]
    public async Task Bff_read_rejects_duplicate_unknown_encoded_and_invalid_queries(string route)
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();

        using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
    }

    [Fact]
    public async Task Bff_read_routes_enforce_their_role_boundaries()
    {
        const string partyId = "11111111-1111-1111-1111-111111111111";
        const string accountId = "22222222-2222-2222-2222-222222222222";
        const string periodId = "44444444-4444-4444-4444-444444444444";
        var routes = new (string Route, string[] AllowedRoles)[]
        {
            ("/bff/parties?query=Jamie", ["teller", "customer-service", "ops", "auditor"]),
            ($"/bff/parties/{partyId}/summary", ["teller", "customer-service", "ops", "auditor"]),
            ($"/bff/parties/{partyId}/accounts", ["teller", "customer-service", "ops", "auditor"]),
            ("/bff/products/catalog", ["teller", "customer-service", "ops", "auditor"]),
            ($"/bff/finance/accounts/{accountId}/statements", ["ops", "auditor"]),
            ($"/bff/finance/accounts/{accountId}/statements/{partyId}", ["ops", "auditor"]),
            ("/bff/finance/trial-balance", ["ops", "auditor"]),
            ($"/bff/finance/periods/{periodId}", ["ops", "auditor"]),
            ($"/bff/finance/periods/{periodId}/readiness?periodStart=2026-10-01&periodEnd=2026-10-31", ["ops", "auditor"]),
            ($"/bff/accruals/accounts/{accountId}/input-status?businessDate=2026-10-31", ["ops"])
        };
        var roles = new[] { "teller", "customer-service", "ops", "auditor", "customer", "finance" };
        using var client = CreateHttpsClient();

        foreach (var (route, allowedRoles) in routes)
        foreach (var role in roles)
        {
            _factory.State.SetIdentity(BankTenantRegistry.DemoBank, [role]);
            _factory.Recorder.Clear();
            if (route.StartsWith($"/bff/parties/{partyId}/accounts", StringComparison.Ordinal))
                _factory.Recorder.SetResponse($"/api/tenants/demobank/parties/{partyId}/summary",
                    HttpStatusCode.OK,
                    System.Text.Json.JsonSerializer.Serialize(new { partyId, displayName = "SYNTHETIC Jamie Doe" }));
            using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);
            if (allowedRoles.Contains(role, StringComparer.Ordinal))
            {
                var expectedStatus = route.StartsWith($"/bff/parties/{partyId}/accounts", StringComparison.Ordinal)
                    ? HttpStatusCode.OK
                    : HttpStatusCode.Created;
                Assert.Equal(expectedStatus, response.StatusCode);
                Assert.NotEmpty(_factory.Recorder.Requests);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Empty(_factory.Recorder.Requests);
            }
        }
    }

    [Fact]
    public async Task Malformed_read_resource_ids_return_not_found_not_spa_and_expired_tokens_do_not_forward()
    {
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
        _factory.Recorder.Clear();
        using var client = CreateHttpsClient();

        using var malformed = await client.GetAsync("/bff/parties/not-a-guid/summary",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
        Assert.DoesNotContain("text/html", malformed.Content.Headers.ContentType?.MediaType ?? "");
        Assert.Empty(_factory.Recorder.Requests);
        foreach (var route in new[]
                 {
                     "/bff/parties/not-a-guid/accounts",
                     "/bff/finance/accounts/not-a-guid/statements",
                     "/bff/finance/periods/not-a-guid/readiness?periodStart=2026-10-01&periodEnd=2026-10-31",
                     "/bff/accruals/accounts/not-a-guid/input-status?businessDate=2026-10-31"
                 })
        {
            using var invalidId = await client.GetAsync(route, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, invalidId.StatusCode);
            Assert.DoesNotContain("text/html", invalidId.Content.Headers.ContentType?.MediaType ?? "");
            Assert.Empty(_factory.Recorder.Requests);
        }
        using var emptyFinanceId = await client.GetAsync(
            "/bff/finance/accounts/00000000-0000-0000-0000-000000000000/statements/33333333-3333-3333-3333-333333333333",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, emptyFinanceId.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);

        _factory.State.TokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var expired = await client.GetAsync("/bff/products/catalog",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal("no-store", expired.Headers.CacheControl?.ToString());
        Assert.Empty(_factory.Recorder.Requests);
        _factory.State.SetIdentity(BankTenantRegistry.DemoBank, ["ops"]);
    }

    [Fact]
    public void Forward_allowlist_binds_every_route_to_a_client_and_rejects_open_proxy_shapes()
    {
        const string partyId = "11111111-1111-1111-1111-111111111111";
        const string accountId = "22222222-2222-2222-2222-222222222222";
        const string statementId = "33333333-3333-3333-3333-333333333333";
        const string periodId = "44444444-4444-4444-4444-444444444444";
        const string guid = "00000000-0000-0000-0000-000000000001";
        var allowed = new (string Client, HttpMethod Method, string Path)[]
        {
            ("party-api", HttpMethod.Post, "/api/tenants/demobank/parties"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/parties?query=Jamie&eligibility=all&page=1&pageSize=20"),
            ("party-api", HttpMethod.Get, $"/api/tenants/demobank/parties/{partyId}/summary"),
            ("party-api", HttpMethod.Get, $"/api/tenants/demobank/parties/{partyId}/onboarding"),
            ("accounts-api", HttpMethod.Post, "/api/accounts"),
            ("accounts-api", HttpMethod.Get, "/api/tenants/demobank/accounts?page=1&pageSize=20"),
            ("accounts-api", HttpMethod.Get, $"/api/accounts/{accountId}"),
            ("accounts-api", HttpMethod.Get, $"/api/accounts/{accountId}/balance"),
            ("accounts-api", HttpMethod.Get, $"/api/accounts/{accountId}/transactions"),
            ("accounts-api", HttpMethod.Post, $"/api/accounts/{accountId}/deposits"),
            ("accounts-api", HttpMethod.Get, $"/api/tenants/demobank/parties/{partyId}/accounts?page=1&pageSize=20"),
            ("products-api", HttpMethod.Post, "/api/tenants/demobank/products"),
            ("products-api", HttpMethod.Get, $"/api/tenants/demobank/products/{guid}"),
            ("products-api", HttpMethod.Get, "/api/tenants/demobank/products?asOf=2026-11-04"),
            ("products-api", HttpMethod.Get, "/api/tenants/demobank/products/catalog?status=all&page=1&pageSize=20"),
            ("products-api", HttpMethod.Post, $"/api/tenants/demobank/products/{guid}/versions"),
            ("products-api", HttpMethod.Post, $"/api/tenants/demobank/products/{guid}/versions/1/publish"),
            ("finance-api", HttpMethod.Get, "/api/finance/trial-balance"),
            ("finance-api", HttpMethod.Get, $"/api/finance/accounts/{accountId}/statements?page=1&pageSize=20"),
            ("finance-api", HttpMethod.Get, $"/api/finance/accounts/{accountId}/statements/{statementId}"),
            ("finance-api", HttpMethod.Get, $"/api/finance/periods/{periodId}"),
            ("finance-api", HttpMethod.Get, $"/api/finance/periods/{periodId}/readiness?periodStart=2026-10-01&periodEnd=2026-10-31"),
            ("accruals-api", HttpMethod.Get,
                $"/api/tenants/demobank/accruals/accounts/{accountId}/input-status?businessDate=2026-10-31&sourceEventIds=")
        };
        foreach (var (targetClient, method, path) in allowed)
            Assert.True(PortalHttp.IsAllowlisted(targetClient, method, path, "demobank"),
                $"{method} {targetClient} {path}");

        var denied = new (string Client, HttpMethod Method, string Path)[]
        {
            ("accounts-api", HttpMethod.Get, "/api/tenants/harborcu/accounts?page=1&pageSize=20"),
            ("accounts-api", HttpMethod.Get, "/api/tenants/demobank/accounts?pageSize=101"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/accounts?pageSize=20"),
            ("finance-api", HttpMethod.Post, "/api/finance/trial-balance"),
            ("products-api", HttpMethod.Get, "/api/tenants/harborcu/products/catalog?status=all&page=1&pageSize=20"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/parties?query=Jamie&query=Alex"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/parties?query=Jamie&extra=x"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/parties?query=Jamie%26pageSize%3D100"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/parties?query=Jamie&page%53ize=2"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/parties?query=Jamie&tenantId=harborcu"),
            ("finance-api", HttpMethod.Get, $"/api/finance/accounts/{accountId}/statements/{statementId}?tenantId=harborcu"),
            ("accruals-api", HttpMethod.Get, "https://evil.example/api/tenants/demobank/accruals"),
            ("party-api", HttpMethod.Get, "/api/tenants/demobank/parties/%2e%2e/summary"),
            ("party-api", HttpMethod.Get, "//evil.example/api/tenants/demobank/parties")
        };
        foreach (var (targetClient, method, path) in denied)
            Assert.False(PortalHttp.IsAllowlisted(targetClient, method, path, "demobank"),
                $"{method} {targetClient} {path}");
        Assert.False(PortalHttp.IsAllowlisted("party-api", HttpMethod.Get,
            $"/api/tenants/harborcu/parties/{partyId}/summary", "demobank"));
        Assert.False(PortalHttp.IsAllowlisted("party-api", HttpMethod.Get,
            $"/api/tenants/demobank/parties/{partyId}/summary", "unknown"));
    }

    private void AssertForwarded(HttpMethod method, string path, string targetClient)
    {
        var forwarded = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal(method, forwarded.Method);
        Assert.Equal(path, forwarded.Path);
        Assert.Equal(targetClient, forwarded.TargetClient);
        Assert.Equal("Bearer", forwarded.AuthorizationScheme);
        Assert.Equal("test-access-token", forwarded.AccessToken);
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
    public string SessionId { get; private set; } = Guid.NewGuid().ToString("D");

    public void SetIdentity(string tenantId, string[] roles)
    {
        TenantId = tenantId;
        Issuer = BankTenantRegistry.DevelopmentBanks.Single(bank => bank.TenantId == tenantId).Issuer;
        Roles = roles;
        Authenticated = true;
        TokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        SessionId = Guid.NewGuid().ToString("D");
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
            foreach (var bank in BankTenantRegistry.DevelopmentBanks)
            {
                services.Configure<OpenIdConnectOptions>(bank.Realm, options => options.RequireHttpsMetadata = false);
                services.PostConfigure<OpenIdConnectOptions>(bank.Realm, options =>
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration
                    {
                        Issuer = bank.Issuer,
                        EndSessionEndpoint = $"{bank.Issuer}/protocol/openid-connect/logout"
                    }));
            }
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
                .ConfigurePrimaryHttpMessageHandler(provider =>
                    new RecordingHandler(provider.GetRequiredService<ForwardedRequestRecorder>(), "party-api"));
            services.AddHttpClient("products-api")
                .ConfigurePrimaryHttpMessageHandler(provider =>
                    new RecordingHandler(provider.GetRequiredService<ForwardedRequestRecorder>(), "products-api"));
            services.AddHttpClient("accounts-api")
                .ConfigurePrimaryHttpMessageHandler(provider =>
                    new RecordingHandler(provider.GetRequiredService<ForwardedRequestRecorder>(), "accounts-api"));
            services.AddHttpClient("finance-api")
                .ConfigurePrimaryHttpMessageHandler(provider =>
                    new RecordingHandler(provider.GetRequiredService<ForwardedRequestRecorder>(), "finance-api"));
            services.AddHttpClient("accruals-api")
                .ConfigurePrimaryHttpMessageHandler(provider =>
                    new RecordingHandler(provider.GetRequiredService<ForwardedRequestRecorder>(), "accruals-api"));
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
            new(PortalCsrfSessionBinding.SessionClaim, state.SessionId),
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
    private readonly Dictionary<string, (HttpStatusCode StatusCode, string Body)> _responses = new(StringComparer.Ordinal);
    public IReadOnlyList<ForwardedRequest> Requests => _requests;
    public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.Created;
    public string ResponseBody { get; set; } =
        """{"partyId":"11111111-1111-1111-1111-111111111111","onboardingCaseId":"22222222-2222-2222-2222-222222222222"}""";
    public string ContentType { get; set; } = "application/json";
    public void Add(ForwardedRequest request) => _requests.Add(request);
    public void SetResponse(string pathAndQuery, HttpStatusCode statusCode, string body) =>
        _responses[pathAndQuery] = (statusCode, body);
    public (HttpStatusCode StatusCode, string Body) ResponseFor(string pathAndQuery) =>
        _responses.TryGetValue(pathAndQuery, out var response) ? response : (StatusCode, ResponseBody);
    public void Clear()
    {
        _requests.Clear();
        _responses.Clear();
        StatusCode = HttpStatusCode.Created;
        ContentType = "application/json";
        ResponseBody = """{"partyId":"11111111-1111-1111-1111-111111111111","onboardingCaseId":"22222222-2222-2222-2222-222222222222"}""";
    }
}

public sealed record ForwardedRequest(
    HttpMethod Method,
    string Path,
    string? TargetClient,
    string? AuthorizationScheme,
    string? AccessToken,
    string? IdempotencyKey,
    string? Body = null);

public sealed class RecordingHandler(ForwardedRequestRecorder recorder, string targetClient) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.PathAndQuery;
        recorder.Add(new ForwardedRequest(
            request.Method,
            path,
            targetClient,
            request.Headers.Authorization?.Scheme,
            request.Headers.Authorization?.Parameter,
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null,
            request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
        var (statusCode, body) = recorder.ResponseFor(path);
        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, recorder.ContentType)
        };
    }
}
