extern alias AccountsApi;

using Alba;
using CoreBanking.Accounts.Api;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Accounts.Api.Identity;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Npgsql;
using Wolverine;
using Wolverine.Marten;
using Xunit;
using AccountsProgram = AccountsApi::Program;

namespace CoreBanking.Tests;

public sealed class AccountProductionHttpFixture(AspireFixture fixture) : IAsyncLifetime
{
    private readonly string _schema = $"e9_http_{Guid.NewGuid():N}";
    private readonly Dictionary<string, string> _connections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _ownerPartyIds = new(StringComparer.Ordinal);
    private IAlbaHost? _host;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    public IAlbaHost Host => _host!;
    public string Schema => _schema;
    public IReadOnlyDictionary<string, string> Connections => _connections;
    public IReadOnlyDictionary<string, string> OwnerPartyIds => _ownerPartyIds;

    public async ValueTask InitializeAsync()
    {
        try
        {
            var configuration = new Dictionary<string, string?>
            {
                ["ServiceProvenance:BrokerUserId"] = "accounts-service",
                ["ConnectionStrings:rabbitmq"] = await fixture.GetConnectionStringAsync("rabbitmq-accounts"),
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = ""
            };
            foreach (var name in new[] { "accounts-master", "accounts-demobank", "accounts-harborcu" })
            {
                var connection = await fixture.GetConnectionStringAsync(name)
                    ?? throw new InvalidOperationException("Missing fixture database resource.");
                _connections.Add(name, connection);
                configuration.Add($"ConnectionStrings:{name}", connection);
            }

            for (var index = 0; index < BankTenantRegistry.DevelopmentBanks.Count; index++)
            {
                var bank = BankTenantRegistry.DevelopmentBanks[index];
                configuration[$"BankTenants:{index}:TenantId"] = bank.TenantId;
                configuration[$"BankTenants:{index}:Realm"] = bank.Realm;
                configuration[$"BankTenants:{index}:Issuer"] = bank.Issuer;
                configuration[$"BankTenants:{index}:AccountsConnectionName"] = bank.AccountsConnectionName;
                configuration[$"BankTenants:{index}:FinanceConnectionName"] = bank.FinanceConnectionName;
                configuration[$"BankTenants:{index}:ServiceClientId"] = bank.ServiceClientId;
            }

            _host = await AlbaHost.For<AccountsProgram>(builder =>
            {
                // Use the production local-HTTP identity mode, not an authentication stub.
                builder.UseEnvironment(Environments.Development);
                builder.ConfigureLogging(logging => logging.ClearProviders());
                builder.ConfigureServices(services =>
                {
                    services.ConfigureMarten(options => options.DatabaseSchemaName = _schema);
                    services.ConfigureWolverine(options =>
                    {
                        // The test runner, rather than Accounts, is the process entry assembly.
                        options.ApplicationAssembly = typeof(AccountsProgram).Assembly;
                        options.Durability.MessageStorageSchemaName = _schema;
                    });
                    // The external Aspire Accounts process owns all production Rabbit consumers.
                    services.DisableAllExternalWolverineTransports();
                    services.RunWolverineInSoloMode();
                });
            }, ConfigurationOverride.Create(configuration));

            var identity = new IdentityProbe(fixture);
            foreach (var bank in BankTenantRegistry.DevelopmentBanks)
            {
                var token = await identity.TokenAsync(bank.TenantId, "customer");
                var owner = new JsonWebToken(token).GetClaim("party_id").Value;
                _ownerPartyIds.Add(bank.TenantId, owner);
                using var session = Host.DocumentStore().LightweightSession(bank.TenantId);
                session.Events.StartStream<DepositAccount>(AccountProductionHttpTests.AccountId,
                    AccountProductionHttpTests.Opened(bank.TenantId, owner));
                session.Events.StartStream<DepositAccount>(AccountProductionHttpTests.OtherPartyAccountId,
                    AccountProductionHttpTests.Opened(bank.TenantId, SyntheticTestData.IdFor("production-http/other-party").ToString("D")));
                if (bank.TenantId == SyntheticTestData.DemoBankTenant)
                    session.Events.StartStream<DepositAccount>(AccountProductionHttpTests.DemoOnlyAccountId,
                        AccountProductionHttpTests.Opened(bank.TenantId, owner));
                await session.SaveChangesAsync(Cancellation);
            }
        }
        catch (Exception exception)
        {
            await DisposeAsync();
            // Startup exceptions can contain resource credentials; report only their types.
            throw new InvalidOperationException($"Production Accounts Alba initialization failed ({exception.GetType().FullName}).");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_host is not null)
            {
                await _host.DisposeAsync();
                _host = null;
            }
        }
        finally
        {
            foreach (var connectionString in _connections.Values)
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand($"drop schema if exists \"{_schema}\" cascade", connection);
                await command.ExecuteNonQueryAsync();
                await using var verify = new NpgsqlCommand(
                    "select count(*) from information_schema.schemata where schema_name = @schema", connection);
                verify.Parameters.AddWithValue("schema", _schema);
                Assert.Equal(0L, await verify.ExecuteScalarAsync());
            }
        }
    }
}

[Collection(AspireCollection.Name)]
public sealed class AccountProductionHttpTests(AspireFixture fixture, AccountProductionHttpFixture accounts)
    : IClassFixture<AccountProductionHttpFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    internal static Guid AccountId => SyntheticTestData.IdFor("production-http/shared-account");
    internal static Guid OtherPartyAccountId => SyntheticTestData.IdFor("production-http/other-party-account");
    internal static Guid DemoOnlyAccountId => SyntheticTestData.IdFor("production-http/demo-only-account");
    private IAlbaHost Host => accounts.Host;

    [Fact]
    public async Task FullProductionStartupRegistersReadinessPersistenceAndWriteRoutes()
    {
        Assert.Contains(Host.Services.GetServices<IHostedService>(), service => service is BankRealmReadiness);
        Assert.Equal(accounts.Schema, Host.DocumentStore().Options.DatabaseSchemaName);
        var routes = Host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText).ToArray();
        Assert.Contains("/api/accounts", routes);
        Assert.Contains("/api/tenants/{tenantId}/accounts", routes);
        Assert.Contains("/api/accounts/{id}", routes);
        Assert.Contains("/api/tenants/{tenantId}/accounts/{id}", routes);
        await GetAsync("/health", null, 200);
        await GetAsync("/ping", null, 401);

        foreach (var bank in BankTenantRegistry.DevelopmentBanks)
        {
            using var session = Host.DocumentStore().QuerySession(bank.TenantId);
            var account = await session.Events.AggregateStreamAsync<DepositAccount>(AccountId, token: Cancellation);
            Assert.NotNull(account);
            Assert.Equal(accounts.OwnerPartyIds[bank.TenantId], account.PartyId);
            Assert.Equal(Amount(bank.TenantId), account.OpeningAmount);
            Assert.Single(await session.Events.FetchStreamAsync(AccountId, token: Cancellation));
        }
        foreach (var connectionString in accounts.Connections.Values)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(Cancellation);
            await using var command = new NpgsqlCommand(
                "select count(*) from pg_tables where schemaname = @schema and tablename = 'wolverine_incoming_envelopes'", connection);
            command.Parameters.AddWithValue("schema", accounts.Schema);
            Assert.Equal(1L, await command.ExecuteScalarAsync(Cancellation));
        }
    }

    [Theory]
    [InlineData("demobank", "customer")]
    [InlineData("demobank", "teller")]
    [InlineData("demobank", "customer-service")]
    [InlineData("demobank", "ops")]
    [InlineData("demobank", "auditor")]
    [InlineData("harborcu", "customer")]
    [InlineData("harborcu", "teller")]
    [InlineData("harborcu", "customer-service")]
    [InlineData("harborcu", "ops")]
    [InlineData("harborcu", "auditor")]
    public async Task ValidRealmTokensReadThePersistedAccountOnBothRoutes(string tenant, string role)
    {
        var token = await new IdentityProbe(fixture).TokenAsync(tenant, role);
        var unscoped = await GetAsync($"/api/accounts/{AccountId}", token, 200);
        AssertResponse((await unscoped.ReadAsJsonAsync<GetAccountResponse>())!, tenant);
        var scoped = await GetAsync($"/api/tenants/{tenant}/accounts/{AccountId}", token, 200);
        var account = (await scoped.ReadAsJsonAsync<GetTenantAccountResponse>())!;
        AssertResponse(new(account.Id, account.OpeningAmount, account.Currency, account.Status, account.Terms, account.BusinessDate), tenant);
        Assert.Equal(tenant, scoped.Context.User.FindFirst(BankTenantRegistry.CanonicalTenantClaim)?.Value);
        Assert.Equal(tenant, unscoped.Context.User.FindFirst(BankTenantRegistry.CanonicalTenantClaim)?.Value);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task UnknownAccountsAreRealNotFoundResponses(string tenant)
    {
        var token = await new IdentityProbe(fixture).TokenAsync(tenant, "teller");
        var unknown = SyntheticTestData.IdFor("production-http/missing-account");
        await GetAsync($"/api/accounts/{unknown}", token, 404);
        await GetAsync($"/api/tenants/{tenant}/accounts/{unknown}", token, 404);
        using var session = Host.DocumentStore().QuerySession(tenant);
        Assert.Empty(await session.Events.FetchStreamAsync(unknown, token: Cancellation));
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task AnonymousAndInvalidSignatureReadsAreUnauthorized(string tenant)
    {
        var token = await new IdentityProbe(fixture).TokenAsync(tenant, "teller");
        var signatureStart = token.LastIndexOf('.') + 1;
        var tampered = token[..signatureStart] + (token[signatureStart] == 'A' ? 'B' : 'A') + token[(signatureStart + 1)..];
        foreach (var url in new[] { $"/api/accounts/{AccountId}", $"/api/tenants/{tenant}/accounts/{AccountId}" })
        {
            var anonymous = await GetAsync(url, null, 401);
            Assert.Equal("Bearer", anonymous.Context.Response.Headers.WWWAuthenticate.ToString());
            await GetAsync(url, tampered, 401);
        }
        await GetAsync("/not-an-account-endpoint", null, 404);
    }

    [Theory]
    [InlineData("demobank", "harborcu")]
    [InlineData("harborcu", "demobank")]
    public async Task ForeignAndUnprovisionedTenantPathsAreForbidden(string tenant, string foreignTenant)
    {
        var token = await new IdentityProbe(fixture).TokenAsync(tenant, "teller");
        await GetAsync($"/api/tenants/{foreignTenant}/accounts/{AccountId}", token, 403);
        await GetAsync($"/api/tenants/unprovisioned/accounts/{AccountId}", token, 403);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task ValidServiceIdentityWithoutAReadRoleIsForbidden(string tenant)
    {
        var token = await DemoIdentity.Load(tenant).GetServiceTokenAsync(fixture.Keycloak, "finance-jobs");
        foreach (var url in new[] { $"/api/accounts/{AccountId}", $"/api/tenants/{tenant}/accounts/{AccountId}" })
        {
            var result = await GetAsync(url, token, 403);
            Assert.True(result.Context.User.Identity?.IsAuthenticated);
            Assert.Equal(tenant, result.Context.User.FindFirst(BankTenantRegistry.CanonicalTenantClaim)?.Value);
            foreach (var role in new[] { "customer", "teller", "customer-service", "ops", "auditor" })
                Assert.False(result.Context.User.IsInRole(role));
        }
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task CustomerOwnershipHidesOtherPartiesWhileStaffCanRead(string tenant)
    {
        var identity = new IdentityProbe(fixture);
        var customer = await identity.TokenAsync(tenant, "customer");
        var teller = await identity.TokenAsync(tenant, "teller");
        foreach (var url in new[] { $"/api/accounts/{OtherPartyAccountId}", $"/api/tenants/{tenant}/accounts/{OtherPartyAccountId}" })
        {
            await GetAsync(url, customer, 404);
            await GetAsync(url, teller, 200);
        }
    }

    [Fact]
    public async Task UnscopedAndScopedReadsDoNotSearchAnotherTenantDatabase()
    {
        var token = await new IdentityProbe(fixture).TokenAsync("harborcu", "teller");
        await GetAsync($"/api/accounts/{DemoOnlyAccountId}", token, 404);
        await GetAsync($"/api/tenants/harborcu/accounts/{DemoOnlyAccountId}", token, 404);
        using var demo = Host.DocumentStore().QuerySession("demobank");
        using var harbor = Host.DocumentStore().QuerySession("harborcu");
        Assert.Single(await demo.Events.FetchStreamAsync(DemoOnlyAccountId, token: Cancellation));
        Assert.Empty(await harbor.Events.FetchStreamAsync(DemoOnlyAccountId, token: Cancellation));
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task ProductionWriteRoutesEnforceAuthenticationRolesAndValidation(string tenant)
    {
        var identity = new IdentityProbe(fixture);
        var teller = await identity.TokenAsync(tenant, "teller");
        var customer = await identity.TokenAsync(tenant, "customer");
        var invalid = new OpenAccountRequest(-1m, Currency(tenant), accounts.OwnerPartyIds[tenant],
            SyntheticTestData.IdFor($"production-http/{tenant}/product"), 2, SyntheticTestData.BusinessDate);
        using var session = Host.DocumentStore().QuerySession(tenant);
        var before = (await session.Events.QueryAllRawEvents().ToListAsync(Cancellation))
            .Select(item => (item.Id, item.StreamId, item.Version)).OrderBy(item => item.Id).ToArray();
        foreach (var url in new[] { "/api/accounts", $"/api/tenants/{tenant}/accounts" })
        {
            await PostAsync(url, invalid, null, 401);
            await PostAsync(url, invalid, customer, 403);
            var result = await PostAsync(url, invalid, teller, 400);
            var problem = await result.ReadAsJsonAsync<HttpValidationProblemDetails>();
            Assert.NotNull(problem);
            Assert.Contains(nameof(OpenAccountRequest.OpeningAmount), problem.Errors.Keys);
        }
        using var afterSession = Host.DocumentStore().QuerySession(tenant);
        var after = (await afterSession.Events.QueryAllRawEvents().ToListAsync(Cancellation))
            .Select(item => (item.Id, item.StreamId, item.Version)).OrderBy(item => item.Id).ToArray();
        Assert.NotEmpty(before);
        Assert.Equal(before, after);
    }

    private async Task<IScenarioResult> PostAsync(string url, OpenAccountRequest request, string? token, int status)
    {
        var result = await Host.Scenario(scenario =>
        {
            scenario.Post.Json(request).ToUrl(url);
            if (token is not null) scenario.WithRequestHeader("Authorization", $"Bearer {token}");
            scenario.IgnoreStatusCode();
        });
        Assert.Equal(status, result.Context.Response.StatusCode);
        return result;
    }

    private async Task<IScenarioResult> GetAsync(string url, string? token, int status)
    {
        var result = await Host.Scenario(scenario =>
        {
            scenario.Get.Url(url);
            if (token is not null) scenario.WithRequestHeader("Authorization", $"Bearer {token}");
            // Avoid assertion diagnostics that might include bearer headers or serialized bodies.
            scenario.IgnoreStatusCode();
        });
        Assert.Equal(status, result.Context.Response.StatusCode);
        return result;
    }

    private static decimal Amount(string tenant) => tenant == "demobank" ? 123.45m : 67.89m;
    private static string Currency(string tenant) => tenant == "demobank" ? "USD" : "CAD";

    internal static AccountOpened Opened(string tenant, string partyId) =>
        new(Amount(tenant), Currency(tenant), SyntheticTestData.EventTime, partyId,
            new AccountProductTerms(SyntheticTestData.IdFor($"production-http/{tenant}/product"),
                2, SyntheticTestData.BusinessDate, Currency(tenant), 0.02m, [], "Actual365", "ToEven"),
            SyntheticTestData.BusinessDate);

    private static void AssertResponse(GetAccountResponse response, string tenant)
    {
        Assert.Equal(AccountId, response.Id);
        Assert.Equal(Amount(tenant), response.OpeningAmount);
        Assert.Equal(Currency(tenant), response.Currency);
        Assert.Equal("Open", response.Status);
        Assert.Equal(SyntheticTestData.BusinessDate, response.BusinessDate);
        Assert.NotNull(response.Terms);
        Assert.Equal(SyntheticTestData.IdFor($"production-http/{tenant}/product"), response.Terms.ProductId);
        Assert.Equal(2, response.Terms.ProductVersion);
        Assert.Equal(SyntheticTestData.BusinessDate, response.Terms.EffectiveFrom);
        Assert.Equal(Currency(tenant), response.Terms.Currency);
        Assert.Equal(0.02m, response.Terms.AnnualInterestRate);
        Assert.Empty(response.Terms.FeeRules);
        Assert.Equal("Actual365", response.Terms.DayCountConvention);
        Assert.Equal("ToEven", response.Terms.RoundingPolicy);
    }
}
