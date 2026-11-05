using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CoreBanking.Portal;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CoreBanking.Portal.Tests;

public sealed class PortalProcessTests : IClassFixture<PortalWebApplicationFactory>
{
    private readonly PortalWebApplicationFactory _factory;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly string Close = $$"""{"periodId":"{{Id}}","periodStart":"2026-10-01","periodEnd":"2026-10-31","correlationId":"{{Id}}"}""";
    private static readonly string Issue = $$"""{"statementId":"{{Id}}","accountId":"{{Id}}","productId":"{{Id}}","productVersion":1,"periodStart":"2026-10-01","periodEnd":"2026-10-31","correlationId":"{{Id}}"}""";
    private static readonly (string Route, string Client, string Path, string Body, string Role)[] Writes =
    [
        ($"/bff/accounts/{Id:D}/withdrawals", "accounts-api", $"/api/accounts/{Id:D}/withdrawals",
            """{"amount":1.25,"currency":"USD","businessDate":"2026-10-31"}""", "teller"),
        ($"/bff/accounts/{Id:D}/deposits", "accounts-api", $"/api/accounts/{Id:D}/deposits",
            """{"amount":1.25,"currency":"USD","businessDate":"2026-10-31"}""", "teller"),
        ("/bff/ops/eod", "finance-api", "/api/ops/eod", "{}", "ops"),
        ("/bff/accruals/daily", "accruals-api", "/api/tenants/demobank/accruals/daily",
            """{"businessDate":"2026-10-31"}""", "ops"),
        ("/bff/dev/accruals/month-end", "accruals-api", "/api/dev/tenants/demobank/accruals/month-end",
            """{"businessDate":"2026-10-31"}""", "ops"),
        ("/bff/finance/periods/close", "finance-api", "/api/finance/periods/close", Close, "ops"),
        ("/bff/finance/statements", "finance-api", "/api/finance/statements", Issue, "ops")
    ];

    public PortalProcessTests(PortalWebApplicationFactory factory) => _factory = factory;
    private HttpClient Client(PortalWebApplicationFactory? factory = null) => (factory ?? _factory).CreateClient(new()
    { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true });
    private sealed record Session(string CsrfToken, JsonElement Capabilities);
    private static async Task<string> Csrf(HttpClient client) =>
        (await client.GetFromJsonAsync<Session>("/bff/session", TestContext.Current.CancellationToken))!.CsrfToken;
    private static async Task<HttpResponseMessage> Post(HttpClient client, string route, string body, string? csrf,
        params string[] keys)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (csrf is not null) request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrf);
        if (keys.Length > 0) request.Headers.TryAddWithoutValidation("Idempotency-Key", keys);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("teller")]
    [InlineData("ops")]
    [InlineData("auditor")]
    [InlineData("customer-service")]
    [InlineData("customer")]
    [InlineData("accounts-service")]
    [InlineData("finance-jobs")]
    public async Task Exact_write_and_Eod_poll_role_matrix(string role)
    {
        _factory.State.SetIdentity("demobank", [role]);
        using var client = Client();
        var csrf = PortalAuthentication.StaffRoles.Contains(role) ? await Csrf(client) : null;
        foreach (var write in Writes)
        {
            _factory.Recorder.Clear();
            _factory.Recorder.StatusCode = HttpStatusCode.Accepted;
            using var response = await Post(client, write.Route, write.Body, csrf, "stable");
            Assert.Equal(role == write.Role ? HttpStatusCode.Accepted : HttpStatusCode.Forbidden, response.StatusCode);
            if (role != write.Role) { Assert.Empty(_factory.Recorder.Requests); continue; }
            var sent = Assert.Single(_factory.Recorder.Requests);
            Assert.Equal(write.Client, sent.TargetClient); Assert.Equal(write.Path, sent.Path);
            Assert.Equal("test-access-token", sent.AccessToken); Assert.Equal("stable", sent.IdempotencyKey);
            Assert.Equal(_factory.Recorder.ResponseBody, await response.Content.ReadAsStringAsync(Token));
        }
        _factory.Recorder.Clear();
        using var poll = await client.GetAsync($"/bff/ops/eod/{Id:D}", Token);
        Assert.Equal(role == "ops" ? HttpStatusCode.Created : HttpStatusCode.Forbidden, poll.StatusCode);
        if (role == "ops") Assert.Equal($"/api/ops/eod/{Id:D}", Assert.Single(_factory.Recorder.Requests).Path);
    }

    [Fact]
    public async Task Every_write_requires_correct_session_bound_csrf_and_one_valid_key()
    {
        foreach (var write in Writes)
        {
            _factory.State.SetIdentity("demobank", [write.Role]);
            using var client = Client();
            var csrf = await Csrf(client);
            _factory.Recorder.Clear();
            using (var maxLength = await Post(client, write.Route, write.Body, csrf, "!" + new string('~', 127)))
                Assert.Equal(HttpStatusCode.Created, maxLength.StatusCode);
            _factory.Recorder.Clear();
            foreach (var badCsrf in new string?[] { null, "wrong" })
            {
                using var response = await Post(client, write.Route, write.Body, badCsrf, "stable");
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            foreach (var keys in new[] { Array.Empty<string>(), new[] { "" }, new[] { "white space" }, new[] { "é" },
                         new[] { new string('x', 129) }, new[] { "one", "two" } })
            {
                using var response = await Post(client, write.Route, write.Body, csrf, keys);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            _factory.State.SetIdentity("harborcu", [write.Role]);
            using var switched = await Post(client, write.Route, write.Body, csrf, "stable");
            Assert.Equal(HttpStatusCode.BadRequest, switched.StatusCode);
            Assert.Empty(_factory.Recorder.Requests);
            _factory.State.SetIdentity("demobank", [write.Role]);
            var refreshed = await Csrf(client);
            _factory.State.SetIdentity("demobank", [write.Role]);
            using var sameBankNewSignIn = await Post(client, write.Route, write.Body, refreshed, "stable");
            Assert.Equal(HttpStatusCode.BadRequest, sameBankNewSignIn.StatusCode);
        }
    }

    [Fact]
    public async Task Browser_overrides_duplicate_fields_bad_types_and_queries_never_forward()
    {
        foreach (var write in Writes)
        {
            _factory.State.SetIdentity("demobank", [write.Role]);
            using var client = Client(); var csrf = await Csrf(client);
            _factory.Recorder.Clear();
            foreach (var field in new[] { "\"tenantId\":\"harborcu\"", "\"contractVersion\":2", "\"actor\":\"forged\"",
                         "\"businessDate\":\"2026-10-31\",\"businessDate\":\"2026-10-31\"" })
            {
                var body = write.Body[..^1] + (write.Body == "{}" ? "" : ",") + field + "}";
                using var response = await Post(client, write.Route, body, csrf, "stable");
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            using var query = await Post(client, write.Route + "?tenantId=harborcu", write.Body, csrf, "stable");
            Assert.Equal(HttpStatusCode.BadRequest, query.StatusCode);
            using var wrongType = await Post(client, write.Route, """{"businessDate":42}""", csrf, "stable");
            Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
            Assert.Empty(_factory.Recorder.Requests);
        }
    }

    [Fact]
    public async Task Canonical_tenant_run_keys_versions_semantic_ids_and_correlations_are_retained()
    {
        _factory.State.SetIdentity("harborcu", ["ops"]);
        using var client = Client(); var csrf = await Csrf(client);
        _factory.Recorder.Clear();
        using var daily = await Post(client, "/bff/accruals/daily", $$"""{"businessDate":"2026-10-31","correlationId":"{{Id}}"}""", csrf, "stable");
        var sent = Assert.Single(_factory.Recorder.Requests);
        Assert.Equal("/api/tenants/harborcu/accruals/daily", sent.Path);
        using var json = JsonDocument.Parse(sent.Body!);
        Assert.Equal("harborcu:2026-10-31:Daily:calc-v1", json.RootElement.GetProperty("runKey").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("calculationVersion").GetInt32());
        Assert.Equal(Id, json.RootElement.GetProperty("correlationId").GetGuid());
        using var forgedKey = await Post(client, "/bff/accruals/daily", """{"businessDate":"2026-10-31","runKey":"demobank:2026-10-31:Daily:calc-v1"}""", csrf, "stable");
        Assert.Equal(HttpStatusCode.BadRequest, forgedKey.StatusCode);
        foreach (var write in Writes.Where(w => w.Route is "/bff/finance/statements" or "/bff/finance/periods/close"))
        {
            _factory.Recorder.Clear();
            using var response = await Post(client, write.Route, write.Body, csrf, "stable");
            using var forwarded = JsonDocument.Parse(Assert.Single(_factory.Recorder.Requests).Body!);
            Assert.Equal("harborcu", forwarded.RootElement.GetProperty("tenantId").GetString());
            Assert.Equal(1, forwarded.RootElement.GetProperty("contractVersion").GetInt32());
            Assert.Equal(Id, forwarded.RootElement.GetProperty("correlationId").GetGuid());
            Assert.Equal(Id, forwarded.RootElement.GetProperty(write.Route.EndsWith("close") ? "periodId" : "statementId").GetGuid());
        }
    }

    [Fact]
    public void Process_allowlist_is_bound_to_client_method_canonical_path_and_real_environment()
    {
        foreach (var write in Writes)
        {
            Assert.True(PortalReadRoutes.IsAllowlisted(write.Client, HttpMethod.Post, write.Path, "demobank", true));
            Assert.False(PortalReadRoutes.IsAllowlisted("party-api", HttpMethod.Post, write.Path, "demobank", true));
            Assert.False(PortalReadRoutes.IsAllowlisted(write.Client, HttpMethod.Put, write.Path, "demobank", true));
            Assert.False(PortalReadRoutes.IsAllowlisted(write.Client, HttpMethod.Post, write.Path + "?tenantId=harborcu", "demobank", true));
            Assert.False(PortalReadRoutes.IsAllowlisted(write.Client, HttpMethod.Post, "https://untrusted.invalid" + write.Path, "demobank", true));
            Assert.False(PortalReadRoutes.IsAllowlisted(write.Client, HttpMethod.Post, write.Path.Replace("/api/", "/api/%2f"), "demobank", true));
        }
        Assert.False(PortalReadRoutes.IsAllowlisted("accruals-api", HttpMethod.Post,
            "/api/dev/tenants/demobank/accruals/month-end", "demobank"));
        Assert.False(PortalReadRoutes.IsAllowlisted("finance-api", HttpMethod.Post, "/api/finance/statements/reissue", "demobank", true));
    }

    [Fact]
    public async Task Truly_empty_Eod_trigger_still_requires_Csrf_and_key_and_injects_session_tenant()
    {
        _factory.State.SetIdentity("demobank", ["ops"]);
        using var client = Client(); var csrf = await Csrf(client);
        _factory.Recorder.Clear();
        using var missing = await Post(client, "/bff/ops/eod", "", null, "stable");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Empty(_factory.Recorder.Requests);
        using var accepted = await Post(client, "/bff/ops/eod", "", csrf, "stable");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        using var json = JsonDocument.Parse(Assert.Single(_factory.Recorder.Requests).Body!);
        Assert.Equal("demobank", json.RootElement.GetProperty("tenantId").GetString());
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Month_end_is_absent_in_nonDevelopment_even_direct_forward_with_forged_flags(string environment)
    {
        using var factory = new PortalWebApplicationFactory();
        factory.State.SetIdentity("demobank", ["ops"]);
        using var configured = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("DemoFaults:Enabled", "true");
            builder.UseSetting("Portal:EnableMonthEnd", "true");
        });
        using var client = configured.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<Session>("/bff/session", Token);
        Assert.False(session!.Capabilities.GetProperty("monthEnd").GetBoolean());
        using var response = await Post(client, "/bff/dev/accruals/month-end",
            """{"businessDate":"2026-10-31","development":true}""", session.CsrfToken, "stable");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("text/html", response.Content.Headers.ContentType?.ToString() ?? "");
        var http = new DefaultHttpContext { RequestServices = configured.Services };
        using var downstream = new HttpClient(new RecordingHandler(factory.Recorder, "accruals-api"));
        var result = await PortalHttp.ForwardAsync(downstream, "accruals-api", http, "demobank", HttpMethod.Post,
            "/api/dev/tenants/demobank/accruals/month-end", "{}", "stable", TestContext.Current.CancellationToken);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Empty(factory.Recorder.Requests);
    }

    [Theory]
    [InlineData(202)]
    [InlineData(409)]
    [InlineData(422)]
    [InlineData(302)]
    public async Task Downstream_status_body_and_accepted_ids_survive_without_retry_or_redirect(int status)
    {
        _factory.State.SetIdentity("demobank", ["ops"]);
        using var client = Client(); var csrf = await Csrf(client);
        _factory.Recorder.Clear(); _factory.Recorder.StatusCode = (HttpStatusCode)status;
        if (status == 422) _factory.Recorder.ContentType = "application/problem+json";
        _factory.Recorder.ResponseBody = $$"""{"jobId":"{{Id}}","tenantId":"demobank","accepted":true}""";
        using var response = await Post(client, "/bff/ops/eod", "{}", csrf, "stable");
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(_factory.Recorder.ResponseBody, await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(_factory.Recorder.ContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Single(_factory.Recorder.Requests);
        Assert.DoesNotContain("completed", await response.Content.ReadAsStringAsync(Token));
    }
}
