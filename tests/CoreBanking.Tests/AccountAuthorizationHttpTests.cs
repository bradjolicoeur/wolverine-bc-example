using Alba;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;
using Wolverine.Http;
using Xunit;

namespace CoreBanking.Tests;

public sealed class AccountAuthorizationHttpTests(AccountAuthorizationHttpFixture fixture)
    : IClassFixture<AccountAuthorizationHttpFixture>
{
    [Theory]
    [InlineData("/api/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("/api/tenants/demobank/accounts/11111111-1111-1111-1111-111111111111")]
    public async Task AnonymousAccountReadsChallengeBeforeOpeningAMartenSession(string url)
    {
        var result = await fixture.Host.Scenario(scenario =>
        {
            scenario.Get.Url(url);
            scenario.StatusCodeShouldBe(401);
            scenario.Header("WWW-Authenticate").SingleValueShouldEqual("Bearer");
        });

        var endpoint = Assert.IsType<RouteEndpoint>(result.Context.GetEndpoint());
        Assert.Equal(url.StartsWith("/api/tenants/", StringComparison.Ordinal)
            ? "/api/tenants/{tenantId}/accounts/{id}"
            : "/api/accounts/{id}", endpoint.RoutePattern.RawText);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
            authorization => authorization.Policy == BankAuthentication.Policies.AccountRead);
    }

    [Fact]
    public async Task UnknownRouteIsNotMistakenForAnAuthorizationChallenge()
    {
        await fixture.Host.Scenario(scenario =>
        {
            scenario.Get.Url("/not-an-account-endpoint");
            scenario.StatusCodeShouldBe(404);
            scenario.Header("WWW-Authenticate").ShouldNotBeWritten();
        });
    }
}

public sealed class AccountAuthorizationHttpFixture : IAsyncLifetime
{
    public IAlbaHost Host { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing",
            ApplicationName = typeof(AccountAuthorizationHttpFixture).Assembly.GetName().Name,
            Args = []
        });
        builder.Configuration.Sources.Clear();
        var tenants = new BankTenantRegistry("https://identity.invalid/realms/demobank");
        builder.Services.AddSingleton(tenants);
        builder.AddBankAuthentication(tenants);
        builder.Services.PostConfigure<JwtBearerOptions>("demobank", options =>
        {
            options.Backchannel = new HttpClient(new NoIdentityNetworkHandler());
        });

        // Authorization must short-circuit before the real endpoint requests persistence.
        builder.Services.AddScoped<IQuerySession>(_ =>
            throw new InvalidOperationException("Anonymous HTTP requests must not resolve a Marten session."));
        builder.Host.UseWolverine(options =>
        {
            options.Durability.Mode = DurabilityMode.MediatorOnly;
            options.Discovery.DisableConventionalDiscovery()
                .IncludeAssembly(typeof(GetAccountEndpoint).Assembly);
        });
        builder.Services.AddWolverineHttp();

        Host = await AlbaHost.For(builder, app =>
        {
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapWolverineEndpoints(options =>
            {
                options.CustomizeHttpEndpointDiscovery(query => query.Excludes.WithCondition(
                    "Only production account-read endpoints",
                    type => type != typeof(GetAccountEndpoint) && type != typeof(GetTenantAccountEndpoint)));
                options.RequireAuthorizeOnAll();
                options.TenantId.IsClaimTypeNamed(BankTenantRegistry.CanonicalTenantClaim);
            });
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (Host is not null) await Host.DisposeAsync();
    }

    private sealed class NoIdentityNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Anonymous HTTP requests must not contact identity discovery.");
    }
}
