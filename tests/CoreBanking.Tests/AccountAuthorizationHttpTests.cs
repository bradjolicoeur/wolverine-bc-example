using Alba;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.ServiceDefaults;
using JasperFx.CodeGeneration;
using Marten;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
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
        NoAccountQuerySession.Reset();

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
        Assert.Equal(0, NoAccountQuerySession.Resolutions);
    }

    [Fact]
    public async Task AnonymousAccountBrowseChallengesBeforeOpeningAMartenSession()
    {
        NoAccountQuerySession.Reset();
        await fixture.Host.Scenario(scenario =>
        {
            scenario.Get.Url("/api/tenants/demobank/accounts");
            scenario.StatusCodeShouldBe(401);
        });
        Assert.Equal(0, NoAccountQuerySession.Resolutions);
    }

    [Theory]
    [InlineData("customer", "demobank")]
    [InlineData("unrelated", "demobank")]
    [InlineData("auditor", "harborcu")]
    public async Task AccountBrowseDeniesNonstaffAndForeignBankBeforeQuerying(string role, string tenant)
    {
        NoAccountQuerySession.Reset();
        await fixture.Host.Scenario(scenario =>
        {
            scenario.WithRequestHeader(AccountAuthorizationHttpFixture.TestRoleHeader, role);
            scenario.Get.Url($"/api/tenants/{tenant}/accounts");
            scenario.StatusCodeShouldBe(403);
        });
        Assert.Equal(0, NoAccountQuerySession.Resolutions);
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?page=2147483647")]
    [InlineData("?pageSize=101")]
    [InlineData("?page=abc")]
    [InlineData("?page=1&page=2")]
    [InlineData("?tenantId=harborcu")]
    public async Task AccountBrowseRejectsInvalidPaging(string query)
    {
        await fixture.Host.Scenario(scenario =>
        {
            scenario.WithRequestHeader(AccountAuthorizationHttpFixture.TestRoleHeader, "auditor");
            scenario.Get.Url($"/api/tenants/demobank/accounts{query}");
            scenario.StatusCodeShouldBe(400);
        });
    }

    [Fact]
    public async Task UnknownRouteIsNotMistakenForAnAuthorizationChallenge()
    {
        NoAccountQuerySession.Reset();

        await fixture.Host.Scenario(scenario =>
        {
            scenario.Get.Url("/not-an-account-endpoint");
            scenario.StatusCodeShouldBe(404);
            scenario.Header("WWW-Authenticate").ShouldNotBeWritten();
        });

        Assert.Equal(0, NoAccountQuerySession.Resolutions);
    }

    [Theory]
    [InlineData("customer", "/api/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("teller", "/api/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("customer-service", "/api/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("ops", "/api/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("auditor", "/api/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("customer", "/api/tenants/demobank/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("teller", "/api/tenants/demobank/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("customer-service", "/api/tenants/demobank/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("ops", "/api/tenants/demobank/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("auditor", "/api/tenants/demobank/accounts/11111111-1111-1111-1111-111111111111")]
    public async Task AuthorizedReadRolesReachTheProductionEndpointForAnUnknownAccount(string role, string url)
    {
        NoAccountQuerySession.Reset();
        NoAccountEventOperations.Reset();

        var result = await fixture.Host.Scenario(scenario =>
        {
            scenario.WithRequestHeader(AccountAuthorizationHttpFixture.TestRoleHeader, role);
            scenario.Get.Url(url);
            scenario.StatusCodeShouldBe(404);
        });

        var endpoint = Assert.IsType<RouteEndpoint>(result.Context.GetEndpoint());
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
            authorization => authorization.Policy == BankAuthentication.Policies.AccountRead);
        Assert.Equal(1, NoAccountQuerySession.Resolutions);
        Assert.Equal(1, NoAccountEventOperations.AggregateReads);
    }

    [Theory]
    [InlineData("/api/accounts/11111111-1111-1111-1111-111111111111")]
    [InlineData("/api/tenants/demobank/accounts/11111111-1111-1111-1111-111111111111")]
    public async Task RoleWithoutAccountReadPermissionIsForbiddenBeforeQuerying(string url)
    {
        NoAccountQuerySession.Reset();
        NoAccountEventOperations.Reset();

        await fixture.Host.Scenario(scenario =>
        {
            scenario.WithRequestHeader(AccountAuthorizationHttpFixture.TestRoleHeader, "unrelated");
            scenario.Get.Url(url);
            scenario.StatusCodeShouldBe(403);
        });

        Assert.Equal(0, NoAccountQuerySession.Resolutions);
        Assert.Equal(0, NoAccountEventOperations.AggregateReads);
    }

    [Fact]
    public async Task TenantScopedReadForAnotherBankIsForbiddenBeforeQuerying()
    {
        NoAccountQuerySession.Reset();
        NoAccountEventOperations.Reset();

        await fixture.Host.Scenario(scenario =>
        {
            scenario.WithRequestHeader(AccountAuthorizationHttpFixture.TestRoleHeader, "teller");
            scenario.Get.Url("/api/tenants/harborcu/accounts/11111111-1111-1111-1111-111111111111");
            scenario.StatusCodeShouldBe(403);
        });

        Assert.Equal(0, NoAccountQuerySession.Resolutions);
        Assert.Equal(0, NoAccountEventOperations.AggregateReads);
    }
}

public sealed class AccountAuthorizationHttpFixture : IAsyncLifetime
{
    public const string TestRoleHeader = "X-Test-Bank-Role";
    private const string TestAuthenticationScheme = "synthetic-bank-test";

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
        builder.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, SyntheticBankAuthenticationHandler>(
                TestAuthenticationScheme, _ => { });
        builder.Services.PostConfigure<PolicySchemeOptions>(BankAuthentication.Scheme, options =>
        {
            var productionSelector = options.ForwardDefaultSelector;
            options.ForwardDefaultSelector = context =>
                context.Request.Headers.ContainsKey(TestRoleHeader)
                    ? TestAuthenticationScheme
                    : productionSelector?.Invoke(context);
        });
        builder.Services.PostConfigure<JwtBearerOptions>("demobank", options =>
        {
            options.Backchannel = new HttpClient(new NoIdentityNetworkHandler());
        });

        builder.Services.AddScoped<IQuerySession>(_ =>
        {
            NoAccountQuerySession.RecordResolution();
            return DispatchProxy.Create<IQuerySession, NoAccountQuerySession>();
        });
        builder.Host.UseWolverine(options =>
        {
            options.Durability.Mode = DurabilityMode.MediatorOnly;
            options.CodeGeneration.AlwaysUseServiceLocationFor<IQuerySession>();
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
                    type => type != typeof(GetAccountEndpoint) && type != typeof(GetTenantAccountEndpoint) &&
                            type != typeof(GetAccountsEndpoint)));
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

    private sealed class SyntheticBankAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        BankTenantRegistry tenants)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(TestRoleHeader, out var role) ||
                tenants.FindByTenant(BankTenantRegistry.DemoBank) is not { } bank)
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
            [
                new Claim("sub", "synthetic-account-reader"),
                new Claim("tenant_id", bank.TenantId),
                new Claim("iss", bank.Issuer),
                new Claim("preferred_username", "synthetic-account-reader"),
                new Claim("roles", role.ToString())
            ], Scheme.Name, "preferred_username", "roles");
            var principal = new ClaimsPrincipal(identity);
            var resolvedTenant = tenants.ResolveTenant(principal);
            if (resolvedTenant is not null)
                identity.AddClaim(new Claim(BankTenantRegistry.CanonicalTenantClaim, resolvedTenant));

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}

public class NoAccountQuerySession : DispatchProxy
{
    private static int _resolutions;

    public static int Resolutions => Volatile.Read(ref _resolutions);

    public static void RecordResolution() => Interlocked.Increment(ref _resolutions);

    public static void Reset() => Interlocked.Exchange(ref _resolutions, 0);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.Name switch
        {
            "get_Events" => DispatchProxy.Create(targetMethod.ReturnType, typeof(NoAccountEventOperations)),
            "Dispose" => null,
            "DisposeAsync" => ValueTask.CompletedTask,
            _ => targetMethod?.ReturnType == typeof(bool) ? false : null
        };
}

public class NoAccountEventOperations : DispatchProxy
{
    private static int _aggregateReads;

    public static int AggregateReads => Volatile.Read(ref _aggregateReads);

    public static void Reset() => Interlocked.Exchange(ref _aggregateReads, 0);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != "AggregateStreamAsync")
            return null;

        Interlocked.Increment(ref _aggregateReads);
        var returnType = targetMethod.ReturnType;
        var genericArgument = returnType.GetGenericArguments().Single();
        var methodName = returnType.GetGenericTypeDefinition() == typeof(ValueTask<>)
            ? nameof(NullValueTask)
            : nameof(NullTask);
        return typeof(NoAccountEventOperations)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(genericArgument)
            .Invoke(null, null);
    }

    private static Task<T?> NullTask<T>() where T : class => Task.FromResult<T?>(null);

    private static ValueTask<T?> NullValueTask<T>() where T : class => ValueTask.FromResult<T?>(null);
}
