extern alias PortalService;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Alba;
using CoreBanking.Portal;
using CoreBanking.Processes;
using Marten;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using PortalProgram = PortalService::Program;

namespace CoreBanking.Tests;

public sealed class BffProcessSlice7Tests(ProcessSlice7Fixture fixture) : IClassFixture<ProcessSlice7Fixture>
{
    private sealed record Session(string CsrfToken);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Actual_BFF_timeout_after_service_commit_then_fresh_sessions_and_service_restart_replay_same_job()
    {
        var key = Guid.NewGuid().ToString("D");
        var body = new { correlationId = Guid.NewGuid() };
        using (var portal = new ProcessBffFactory(fixture.Finance, loseFirstResponse: true))
        using (var browser = portal.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false }))
        {
            var session = await browser.GetFromJsonAsync<Session>("/bff/session", Token);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/ops/eod") { Content = JsonContent.Create(body) };
            request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
            request.Headers.Add("Idempotency-Key", key);
            using var timeout = await browser.SendAsync(request, Token);
            Assert.True(timeout.StatusCode == HttpStatusCode.GatewayTimeout, await timeout.Content.ReadAsStringAsync(Token));
            Assert.Equal(1, portal.SendCount);
            Assert.Equal("synthetic-human-ops-token", portal.LastBearer);
        }
        Guid originalJob;
        using (var read = fixture.Finance.DocumentStore().QuerySession("demobank"))
        {
            var receipt = Assert.Single(await read.Query<ProcessAdmissionReceipt>().Where(r => r.Key == key).ToListAsync(Token));
            using var accepted = JsonDocument.Parse(receipt.AcceptedJson);
            originalJob = accepted.RootElement.GetProperty("jobId").GetGuid();
        }
        await fixture.RestartFinanceAsync();
        using var freshPortal = new ProcessBffFactory(fixture.Finance, loseFirstResponse: false);
        using var freshBrowser = freshPortal.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var freshSession = await freshBrowser.GetFromJsonAsync<Session>("/bff/session", Token);
        using var retry = new HttpRequestMessage(HttpMethod.Post, "/bff/ops/eod") { Content = JsonContent.Create(body) };
        retry.Headers.Add("X-CSRF-TOKEN", freshSession!.CsrfToken);
        retry.Headers.Add("Idempotency-Key", key);
        using var response = await freshBrowser.SendAsync(retry, Token);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Token));
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal(originalJob, result.GetProperty("jobId").GetGuid());
        Assert.True(result.GetProperty("accepted").GetBoolean());
        Assert.False(result.TryGetProperty("completed", out _));
        Assert.Equal(1, freshPortal.SendCount);
        Assert.Equal(1, await fixture.PublicationCountAsync("finance", "demobank", originalJob.ToString("D")));
        using var exact = new HttpRequestMessage(HttpMethod.Post, "/bff/ops/eod") { Content = JsonContent.Create(body) };
        exact.Headers.Add("X-CSRF-TOKEN", freshSession.CsrfToken); exact.Headers.Add("Idempotency-Key", key);
        using var duplicate = await freshBrowser.SendAsync(exact, Token);
        Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
        Assert.Equal(originalJob, (await duplicate.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("jobId").GetGuid());
        using var changed = new HttpRequestMessage(HttpMethod.Post, "/bff/ops/eod")
            { Content = JsonContent.Create(new { correlationId = Guid.NewGuid() }) };
        changed.Headers.Add("X-CSRF-TOKEN", freshSession.CsrfToken); changed.Headers.Add("Idempotency-Key", key);
        using var conflict = await freshBrowser.SendAsync(changed, Token);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(3, freshPortal.SendCount);
        Assert.Equal(1, await fixture.PublicationCountAsync("finance", "demobank", originalJob.ToString("D")));
    }

    private sealed class ProcessBffFactory(IAlbaHost finance, bool loseFirstResponse) : WebApplicationFactory<PortalProgram>
    {
        public int SendCount;
        public string? LastBearer;
        private readonly string _sessionId = Guid.NewGuid().ToString("D");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new BffTestSession(_sessionId));
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "slice7-bff";
                    options.DefaultChallengeScheme = "slice7-bff";
                }).AddScheme<AuthenticationSchemeOptions, BffTestAuthentication>("slice7-bff", _ => { });
                services.AddHttpClient("finance-api").ConfigurePrimaryHttpMessageHandler(() =>
                    new ServiceBridge(finance, this, loseFirstResponse));
            });
        }
    }

    private sealed class ServiceBridge(IAlbaHost finance, ProcessBffFactory owner, bool loseResponse) : HttpMessageHandler
    {
        private readonly HttpClient _client = finance.Server.CreateClient();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            owner.SendCount++;
            owner.LastBearer = request.Headers.Authorization?.Parameter;
            Assert.Equal("synthetic-human-ops-token", owner.LastBearer);
            using var forwarded = new HttpRequestMessage(request.Method, request.RequestUri!.PathAndQuery);
            forwarded.Headers.Authorization = request.Headers.Authorization;
            if (request.Headers.TryGetValues("Idempotency-Key", out var keys))
                forwarded.Headers.TryAddWithoutValidation("Idempotency-Key", keys);
            if (request.Content is not null)
                forwarded.Content = new StringContent(await request.Content.ReadAsStringAsync(token),
                    System.Text.Encoding.UTF8, "application/json");
            forwarded.Headers.Add("test-role", "ops");
            forwarded.Headers.Add("test-tenant", "demobank");
            var response = await _client.SendAsync(forwarded, token);
            if (loseResponse && owner.SendCount == 1)
            {
                Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(token));
                response.Dispose();
                throw new TaskCanceledException("Synthetic lost response after admission commit.");
            }
            return response;
        }
        protected override void Dispose(bool disposing) { if (disposing) _client.Dispose(); base.Dispose(disposing); }
    }

    public sealed record BffTestSession(string SessionId);
    public sealed class BffTestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder, BffTestSession session)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim("sub", "synthetic-ops"), new Claim("preferred_username", "synthetic-ops"), new Claim("roles", "ops"),
                new Claim("tenant_id", "demobank"), new Claim("core_banking_issuer", "http://localhost:18080/realms/demobank"),
                new Claim(PortalCsrfSessionBinding.SessionClaim, session.SessionId)
            }, Scheme.Name, "preferred_username", "roles");
            var properties = new AuthenticationProperties();
            properties.StoreTokens([
                new AuthenticationToken { Name = "access_token", Value = "synthetic-human-ops-token" },
                new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.UtcNow.AddHours(1).ToString("O") }
            ]);
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), properties, Scheme.Name)));
        }
    }
}
