extern alias ProductsService;

using System.Reflection;
using System.Diagnostics;
using System.ComponentModel;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Alba;
using Microsoft.AspNetCore.Hosting;
using DomainTerms = CoreBanking.Products.Service.Domain.ProductTerms;
using Wolverine.Runtime.Routing;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Features;
using CoreBanking.Products.Service.Identity;
using CoreBanking.Products.Service.Messaging;
using RabbitMQ.Client;
using Wolverine.RabbitMQ.Internal;
using CoreBanking.ServiceDefaults;
using JasperFx.Events.Projections;
using Marten;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Tracking;
using Xunit;
using ProductsProgram = ProductsService::Program;

namespace CoreBanking.Tests;

public sealed class ProductSlice3Fixture : IAsyncLifetime
{
    public IAlbaHost Host { get; private set; } = null!;
    public IDocumentStore Store => Host.DocumentStore();
    public string Schema { get; } = $"products_slice3_{Guid.NewGuid():N}";
    private string _containerTool = "";
    private readonly string _container = $"products-slice3-{Guid.NewGuid():N}";
    private int _port;
    private bool _containerStarted;
    public string Connection(string database) => $"Host=localhost;Port={_port};Database={database};Username=postgres";

    public async ValueTask InitializeAsync()
    {
        foreach (var tool in new[] { "docker", "podman" })
        {
            try
            {
                await ContainerCommandAsync(tool, "version", "--format", "{{.Server.Version}}");
                _containerTool = tool;
                break;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException) { }
        }
        if (_containerTool.Length == 0) throw new InvalidOperationException("Products isolated database tests require Docker or Podman.");
        try
        {
            await ContainerCommandAsync(_containerTool, "run", "--rm", "-d", "--name", _container,
                "-e", "POSTGRES_HOST_AUTH_METHOD=trust", "-p", "127.0.0.1::5432", "docker.io/library/postgres:18.3");
            _containerStarted = true;
            var address = await ContainerCommandAsync(_containerTool, "port", _container, "5432");
            _port = int.Parse(address.Trim().Split(':').Last(), System.Globalization.CultureInfo.InvariantCulture);
            var ready = false;
            for (var attempt = 0; attempt < 100 && !ready; attempt++)
            {
                try
                {
                    await using var connection = new NpgsqlConnection(Connection("postgres"));
                    await connection.OpenAsync();
                    foreach (var database in new[] { "products-demobank", "products-harborcu", "products-master" })
                    {
                        await using var command = new NpgsqlCommand($"create database \"{database}\"", connection);
                        await command.ExecuteNonQueryAsync();
                    }
                    ready = true;
                }
                catch (NpgsqlException) { await Task.Delay(100); }
            }
            if (!ready) throw new InvalidOperationException("Isolated Products PostgreSQL did not become ready.");
            await StartHostAsync();
        }
        catch
        {
            if (_containerStarted)
            {
                await ContainerCommandAsync(_containerTool, "rm", "--force", _container);
                _containerStarted = false;
            }
            throw;
        }
    }

    private async Task StartHostAsync()
    {
        var config = new Dictionary<string, string?>
        {
            ["ConnectionStrings:products-master"] = Connection("products-master"),
            ["ConnectionStrings:products-demobank"] = Connection("products-demobank"),
            ["ConnectionStrings:products-harborcu"] = Connection("products-harborcu"),
            ["ConnectionStrings:rabbitmq"] = "amqp://guest:guest@localhost:5672",
            ["ServiceProvenance:BrokerUserId"] = "products-service",
            ["ProductMetadataPublication:Enabled"] = "true",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = ""
        };
        for (var index = 0; index < BankTenantRegistry.DevelopmentBanks.Count; index++)
        {
            var bank = BankTenantRegistry.DevelopmentBanks[index];
            config[$"BankTenants:{index}:TenantId"] = bank.TenantId;
            config[$"BankTenants:{index}:Realm"] = bank.Realm;
            config[$"BankTenants:{index}:Issuer"] = bank.Issuer;
            config[$"BankTenants:{index}:AccountsConnectionName"] = bank.AccountsConnectionName;
            config[$"BankTenants:{index}:FinanceConnectionName"] = bank.FinanceConnectionName;
            config[$"BankTenants:{index}:ServiceClientId"] = bank.ServiceClientId;
        }
        Host = await AlbaHost.For<ProductsProgram>(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                    (d.ImplementationType == typeof(BankRealmReadiness) ||
                     d.ImplementationType?.Name.Contains("Daemon", StringComparison.Ordinal) == true)).ToArray())
                    services.Remove(descriptor);
                services.ConfigureMarten(options => options.DatabaseSchemaName = Schema);
                services.ConfigureWolverine(options =>
                {
                    options.ApplicationAssembly = typeof(ProductsProgram).Assembly;
                    options.Durability.MessageStorageSchemaName = Schema;
                });
                services.DisableAllExternalWolverineTransports();
                services.RunWolverineInSoloMode();
                services.Configure<PolicySchemeOptions>(BankAuthentication.Scheme, options =>
                    options.ForwardDefaultSelector = _ => "slice3");
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "slice3";
                    options.DefaultChallengeScheme = "slice3";
                    options.DefaultForbidScheme = "slice3";
                }).AddScheme<AuthenticationSchemeOptions, ProductSlice3Authentication>("slice3", _ => { });
            });
        }, ConfigurationOverride.Create(config));
        foreach (var service in Host.Services.GetServices<IHostedService>())
        {
            if (service.GetType().Name.Contains("Projection", StringComparison.Ordinal) ||
                service.GetType().Name.Contains("Daemon", StringComparison.Ordinal))
                await service.StopAsync(CancellationToken.None);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { if (Host is not null) await Host.DisposeAsync(); }
        finally
        {
            if (_containerStarted)
            {
                await ContainerCommandAsync(_containerTool, "stop", "--time", "1", _container);
                _containerStarted = false;
            }
        }
    }

    private static async Task<string> ContainerCommandAsync(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start container runtime.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await error;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Container runtime operation {arguments[0]} failed.");
        return await output;
    }

}

public sealed class ProductSlice3Authentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers["test-role"].FirstOrDefault();
        if (role is null) return Task.FromResult(AuthenticateResult.NoResult());
        var tenant = Request.Headers["test-tenant"].FirstOrDefault() ?? "demobank";
        var actor = Request.Headers["test-actor"].FirstOrDefault() ?? "synthetic-ops";
        var claims = new[] { new Claim(ClaimTypes.Name, actor), new Claim(ClaimTypes.Role, role),
            new Claim("sub", actor), new Claim("iss", $"http://localhost:18080/realms/{tenant}"),
            new Claim("tenant_id", tenant), new Claim(BankTenantRegistry.CanonicalTenantClaim, tenant) };
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
    }
}

public sealed class ProductSlice3Tests(ProductSlice3Fixture fixture) : IClassFixture<ProductSlice3Fixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private IDocumentStore Store => fixture.Store;
    private static DomainTerms Terms(DateOnly date) => new(date, "USD", 0.02m, [], "Actual365", "ToEven");
    private async Task<ProductCommandResult> InvokeAsync(object command, string tenant = "demobank")
    {
        using var scope = fixture.Host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<ProductCommandResult>(command,
            new DeliveryOptions { TenantId = tenant }, Cancellation);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task DraftRequiresMetadataAndExactReplayIncludesIt(string tenant)
    {
        var id = Guid.NewGuid();
        var key = Guid.NewGuid().ToString("N");
        Assert.Equal(400, (await InvokeAsync(new DraftProduct(id, "Legacy-shaped draft", key), tenant)).Status);
        var draft = new DraftProduct(id, "SYNTHETIC Checking", key, "Checking", $"CODE-{id:N}"[..20].ToUpperInvariant());
        Assert.Equal(201, (await InvokeAsync(draft, tenant)).Status);
        Assert.Equal(id, (await InvokeAsync(draft, tenant)).ProductId);
        Assert.Equal(409, (await InvokeAsync(draft with { ProductType = "Savings" }, tenant)).Status);
        using var read = Store.QuerySession(tenant);
        var events = await read.Events.FetchStreamAsync(id, token: Cancellation);
        Assert.Equal(2, events.Count);
        Assert.IsType<ProductDrafted>(events[0].Data);
        Assert.IsType<ProductDisplayMetadataAssigned>(events[1].Data);
        Assert.Equal(id, (await read.LoadAsync<ProductCodeReservation>(draft.FriendlyCode!, Cancellation))!.ProductId);
    }

    [Fact]
    public async Task CatalogUsesSqlPagingFiltersAndLocalAsyncEvidence()
    {
        var ids = Enumerable.Range(1, 4).Select(_ => Guid.NewGuid()).OrderBy(id => id).ToArray();
        var prefix = $"CATALOG-{Guid.NewGuid():N}";
        using (var write = Store.LightweightSession("harborcu"))
        {
            foreach (var id in ids) write.Events.StartStream<DepositProduct>(id, new ProductDrafted(prefix));
            write.Events.Append(ids[1], new ProductTermsDefined(1, Terms(new(2099, 1, 1))),
                new ProductVersionPublished(1, DateTimeOffset.Parse("2000-01-01T00:00:00Z")),
                new ProductTermsDefined(2, Terms(new(2099, 2, 1))));
            write.Events.Append(ids[2], new ProductRetired(DateTimeOffset.Parse("2000-01-02T00:00:00Z")));
            await write.SaveChangesAsync(Cancellation);
        }
        using (var read = Store.QuerySession("harborcu"))
        {
            var paused = await GetProductCatalogEndpoint.ReadAsync(new(Query: prefix), read, Store, Cancellation);
            Assert.Empty(paused.Items);
            Assert.False(paused.Freshness.IsFresh);
            Assert.True(paused.Freshness.TargetPosition > 0);
        }
        using var daemon = await Store.BuildProjectionDaemonAsync("harborcu");
        await daemon.RebuildProjectionAsync<DepositProduct>(Cancellation);
        using (var read = Store.QuerySession("harborcu"))
        {
            var first = await GetProductCatalogEndpoint.ReadAsync(new(Query: prefix, PageSize: 2), read, Store, Cancellation);
            var second = await GetProductCatalogEndpoint.ReadAsync(new(Query: prefix, Page: 2, PageSize: 2), read, Store, Cancellation);
            Assert.Equal(4, first.TotalItems);
            Assert.True(first.HasNextPage);
            Assert.False(second.HasNextPage);
            Assert.Equal(ids, first.Items.Concat(second.Items).Select(i => i.ProductId));
            Assert.True(first.Freshness.IsFresh);
            Assert.All(first.Items, i => { Assert.Null(i.ProductType); Assert.Null(i.FriendlyCode); });
            var published = await GetProductCatalogEndpoint.ReadAsync(new(ProductCatalogStatus.Published, prefix), read, Store, Cancellation);
            var item = Assert.Single(published.Items);
            Assert.True(item.HasDraftVersions);
            Assert.Equal(1, item.LatestPublishedVersion);
            Assert.Equal(new DateOnly(2099, 1, 1), item.Versions[0].EffectiveFrom);
            var drafts = await GetProductCatalogEndpoint.ReadAsync(new(ProductCatalogStatus.Draft, prefix), read, Store, Cancellation);
            Assert.Equal(2, drafts.TotalItems);
            Assert.All(drafts.Items, i => Assert.Empty(i.Versions));
            Assert.Single((await GetProductCatalogEndpoint.ReadAsync(new(ProductCatalogStatus.Retired, prefix), read, Store, Cancellation)).Items);
            var http = new DefaultHttpContext();
            http.Request.QueryString = new("?asOf=2026-10-01");
            var asOf = Assert.IsAssignableFrom<IValueHttpResult>(await GetProductsEndpoint.Get(http, read, Cancellation));
            Assert.DoesNotContain(Assert.IsAssignableFrom<IEnumerable<CoreBanking.Products.Service.Persistence.ProductVersionDocument>>(asOf.Value),
                v => ids.Contains(v.ProductId));
        }
        using var other = Store.QuerySession("demobank");
        Assert.Empty((await GetProductCatalogEndpoint.ReadAsync(new(Query: prefix), other, Store, Cancellation)).Items);
    }

    [Fact]
    public async Task ProvenEmptySourceIsFreshWithoutProgress()
    {
        // New schema on the same two provisioned tenant databases, with no committed events or progress.
        using var empty = DocumentStore.For(options =>
        {
            options.Connection(fixture.Connection("products-demobank"));
            options.DatabaseSchemaName = $"empty_{Guid.NewGuid():N}";
            options.Projections.Snapshot<DepositProduct>(SnapshotLifecycle.Async);
        });
        try
        {
            await empty.Storage.ApplyAllConfiguredChangesToDatabaseAsync();
            using var read = empty.QuerySession();
            var page = await GetProductCatalogEndpoint.ReadAsync(new(), read, empty, Cancellation);
            Assert.Empty(page.Items);
            Assert.Equal(0, page.Freshness.TargetPosition);
            Assert.Equal(0, page.Freshness.ProjectionPosition);
            Assert.True(page.Freshness.IsFresh);
        }
        finally { await empty.Advanced.Clean.CompletelyRemoveAllAsync(Cancellation); }
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task CodeInsertRaceRetriesAndRetirementNeverReleasesCode(string tenant)
    {
        var winner = Guid.NewGuid();
        var loser = Guid.NewGuid();
        var code = $"RACE-{winner:N}"[..20].ToUpperInvariant();
        var listener = new SaveRace(loser, () => InvokeAsync(new DraftProduct(winner, "Winner", null, "Checking", code), tenant));
        ((StoreOptions)Store.Options).Listeners.Add(listener);
        try
        {
            var result = await InvokeAsync(new DraftProduct(loser, "Loser", null, "Savings", code), tenant);
            Assert.Equal(409, result.Status);
            Assert.True(listener.Fired);
        }
        finally { ((StoreOptions)Store.Options).Listeners.Remove(listener); }
        Assert.Equal(200, (await InvokeAsync(new RetireProduct(winner), tenant)).Status);
        Assert.Equal(409, (await InvokeAsync(new DraftProduct(loser, "Loser", null, "Savings", code), tenant)).Status);
        using var read = Store.QuerySession(tenant);
        Assert.Empty(await read.Events.FetchStreamAsync(loser, token: Cancellation));
        Assert.Equal(winner, (await read.LoadAsync<ProductCodeReservation>(code, Cancellation))!.ProductId);
        var other = tenant == "demobank" ? "harborcu" : "demobank";
        Assert.Equal(201, (await InvokeAsync(new DraftProduct(loser, "Other bank", null, "Savings", code), other)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackfillRacePreservesOneAssignmentAndEveryPublishedVersion(bool competingAssignment)
    {
        var id = Guid.NewGuid();
        var code = $"FILL-{id:N}"[..20].ToUpperInvariant();
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<DepositProduct>(id, new ProductDrafted("SYNTHETIC legacy"),
                new ProductTermsDefined(1, Terms(new(2026, 1, 1))), new ProductVersionPublished(1, DateTimeOffset.UtcNow));
            await write.SaveChangesAsync(Cancellation);
        }
        var listener = new SaveRace(id, async () =>
        {
            if (competingAssignment) return await InvokeAsync(new AssignProductDisplayMetadata(id, "Savings", code));
            using var write = Store.LightweightSession("demobank");
            var stream = await write.Events.FetchForWriting<DepositProduct>(id, Cancellation);
            stream.AppendMany(new ProductTermsDefined(2, Terms(new(2026, 2, 1))), new ProductVersionPublished(2, DateTimeOffset.UtcNow));
            await write.SaveChangesAsync(Cancellation);
            return new ProductCommandResult(id);
        });
        ((StoreOptions)Store.Options).Listeners.Add(listener);
        try
        {
            Assert.Equal(200, (await InvokeAsync(new AssignProductDisplayMetadata(id, "Savings", code))).Status);
            Assert.True(listener.Fired);
        }
        finally { ((StoreOptions)Store.Options).Listeners.Remove(listener); }
        Assert.Equal(200, (await InvokeAsync(new AssignProductDisplayMetadata(id, "Savings", code))).Status);
        Assert.Equal(409, (await InvokeAsync(new AssignProductDisplayMetadata(id, "Checking", code))).Status);
        using var read = Store.QuerySession("demobank");
        var events = await read.Events.FetchStreamAsync(id, token: Cancellation);
        Assert.Single(events.Select(e => e.Data).OfType<ProductDisplayMetadataAssigned>());
        var product = (await read.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation))!;
        Assert.Equal(competingAssignment ? 1 : 2, product.Versions.Count);
        Assert.Equal("Savings", product.ProductType);
        Assert.Equal(1, product.MetadataRevision);
    }

    [Fact]
    public async Task PublicationUsesSeparateMetadataWithProvenanceAndRolloutGate()
    {
        var id = Guid.NewGuid();
        var code = $"PUB-{id:N}"[..20].ToUpperInvariant();
        await InvokeAsync(new DraftProduct(id, "SYNTHETIC immutable economics", null, "Checking", code));
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.Append(id, new ProductTermsDefined(1, Terms(new(2026, 1, 1))));
            await write.SaveChangesAsync(Cancellation);
        }
        using (var write = Store.LightweightSession("demobank"))
        {
            var messages = MetadataContext.Create();
            Assert.Equal(200, (await PublishProductVersionHandler.Handle(new(id, 1), write, messages,
                Options.Create(new ProductMetadataPublicationOptions { Enabled = true }))).Status);
            var capture = (MetadataContext)(object)messages;
            var economic = Assert.IsType<ProductVersionPublishedV1>(capture.Published[0].Message);
            var metadata = Assert.IsType<ProductDisplayMetadataPublishedV1>(capture.Published[1].Message);
            Assert.Equal(economic.ProductId, metadata.ProductId);
            Assert.Equal(economic.ProductVersion, metadata.ProductVersion);
            Assert.Equal(0.02m, economic.AnnualInterestRate);
            Assert.Equal(code, metadata.FriendlyCode);
            Assert.Equal(1, metadata.MetadataRevision);
            Assert.Equal("demobank", capture.Published[1].Options.TenantId);
            Assert.Equal("CoreBanking.Products.Service", capture.Published[1].Options.Headers["publisher"]);
            Assert.Equal($"{id:D}/1", capture.Published[1].Options.Headers["source_event_id"]);
            await write.SaveChangesAsync(Cancellation);
        }
        using var read = Store.QuerySession("demobank");
        var product = (await read.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation))!;
        var disabled = MetadataContext.Create();
        using var session = Store.LightweightSession("demobank");
        await ProductDisplayMetadata.PublishAsync(product, 1, session, disabled, new());
        Assert.Empty(((MetadataContext)(object)disabled).Published);
        Assert.Equal(409, (await RepublishProductDisplayMetadataHandler.Handle(new(id), session, disabled,
            Options.Create(new ProductMetadataPublicationOptions()))).Status);
        var runtime = fixture.Host.Services.GetRequiredService<IWolverineRuntime>();
        Assert.Contains(runtime.RoutingFor(typeof(ProductDisplayMetadataPublishedV1)).Routes.OfType<MessageRoute>(),
            route => route.Sender.Destination.ToString().Contains("products.events", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ops", 200)]
    [InlineData("teller", 200)]
    [InlineData("customer-service", 200)]
    [InlineData("auditor", 200)]
    [InlineData("customer", 403)]
    [InlineData("accounts-service", 403)]
    public async Task CatalogRolePolicyIsStaffOnlyInBothBanks(string role, int status)
    {
        foreach (var tenant in new[] { "demobank", "harborcu" })
            await fixture.Host.Scenario(s =>
            {
                s.WithRequestHeader("test-role", role);
                s.WithRequestHeader("test-tenant", tenant);
                s.Get.Url($"/api/tenants/{tenant}/products/catalog");
                s.StatusCodeShouldBe(status);
            });
    }

    [Fact]
    public async Task CrossBankRequestIsDeniedAndKnownIdReconcilesBeforeProjection()
    {
        var id = Guid.NewGuid();
        await InvokeAsync(new DraftProduct(id, "Immediate", null, "Savings", $"IMM-{id:N}"[..20].ToUpperInvariant()));
        await fixture.Host.Scenario(s =>
        {
            s.WithRequestHeader("test-role", "ops");
            s.WithRequestHeader("test-tenant", "harborcu");
            s.Get.Url($"/api/tenants/demobank/products/{id}");
            s.StatusCodeShouldBe(403);
        });
        var result = await fixture.Host.Scenario(s =>
        {
            s.WithRequestHeader("test-role", "ops");
            s.Get.Url($"/api/tenants/demobank/products/{id}");
            s.StatusCodeShouldBe(200);
        });
        var body = await result.ReadAsJsonAsync<GetProductResponse>();
        Assert.Equal("Savings", body!.ProductType);
        Assert.Empty(body.Versions);
    }

    [Fact]
    public async Task MetadataBackfillPublishesAllExistingVersionsAndReplayDoesNotReemit()
    {
        var id = Guid.NewGuid();
        var terms = Terms(new(2024, 2, 29));
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<DepositProduct>(id, new ProductDrafted("Legacy labels"),
                new ProductTermsDefined(1, terms), new ProductVersionPublished(1, DateTimeOffset.UtcNow),
                new ProductTermsDefined(2, terms), new ProductVersionPublished(2, DateTimeOffset.UtcNow),
                new ProductRetired(DateTimeOffset.UtcNow));
            await write.SaveChangesAsync(Cancellation);
        }
        var code = $"BACK-{id:N}"[..20].ToUpperInvariant();
        var messages = MetadataContext.Create();
        using (var write = Store.LightweightSession("demobank"))
        {
            Assert.Equal(200, (await AssignProductDisplayMetadataHandler.Handle(new(id, "Savings", code), write,
                messages, Options.Create(new ProductMetadataPublicationOptions { Enabled = true }))).Status);
            var emitted = ((MetadataContext)(object)messages).Published.Select(p => Assert.IsType<ProductDisplayMetadataPublishedV1>(p.Message)).ToArray();
            Assert.Equal(new[] { 1, 2 }, emitted.Select(m => m.ProductVersion));
            Assert.All(emitted, m => { Assert.Equal(1, m.MetadataRevision); Assert.Equal(code, m.FriendlyCode); });
            await write.SaveChangesAsync(Cancellation);
        }
        var replay = MetadataContext.Create();
        using (var write = Store.LightweightSession("demobank"))
        {
            await AssignProductDisplayMetadataHandler.Handle(new(id, "Savings", code), write, replay,
                Options.Create(new ProductMetadataPublicationOptions { Enabled = true }));
            await write.SaveChangesAsync(Cancellation);
        }
        Assert.Empty(((MetadataContext)(object)replay).Published);
        using var read = Store.QuerySession("demobank");
        var aggregate = (await read.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation))!;
        Assert.True(aggregate.Retired);
        Assert.All(aggregate.Versions, v =>
        {
            Assert.Equal(terms.EffectiveFrom, v.Terms.EffectiveFrom);
            Assert.Equal(terms.Currency, v.Terms.Currency);
            Assert.Equal(terms.AnnualInterestRate, v.Terms.AnnualInterestRate);
            Assert.Equal(terms.FeeRules, v.Terms.FeeRules);
            Assert.Equal(terms.DayCountConvention, v.Terms.DayCountConvention);
            Assert.Equal(terms.RoundingPolicy, v.Terms.RoundingPolicy);
        });
        using var daemon = await Store.BuildProjectionDaemonAsync("demobank");
        await daemon.RebuildProjectionAsync<DepositProduct>(Cancellation);
        using var projected = Store.QuerySession("demobank");
        var snapshot = (await projected.LoadAsync<DepositProduct>(id, Cancellation))!;
        Assert.Equal(aggregate.FriendlyCode, snapshot.FriendlyCode);
        Assert.Equal(aggregate.ProductType, snapshot.ProductType);
        Assert.Equal(aggregate.MetadataRevision, snapshot.MetadataRevision);
    }

    [Fact]
    public async Task CatalogSearchTreatsWildcardCharactersLiterallyAndMatchesCode()
    {
        var id = Guid.NewGuid();
        var prefix = $"LITERAL-{Guid.NewGuid():N}";
        var code = $"FIND-{id:N}"[..20].ToUpperInvariant();
        await InvokeAsync(new DraftProduct(id, prefix + " %_", null, "Checking", code));
        using var daemon = await Store.BuildProjectionDaemonAsync("demobank");
        await daemon.RebuildProjectionAsync<DepositProduct>(Cancellation);
        using var read = Store.QuerySession("demobank");
        var literal = await GetProductCatalogEndpoint.ReadAsync(new(Query: "%_"), read, Store, Cancellation);
        Assert.Equal(id, Assert.Single(literal.Items).ProductId);
        var codeMatch = await GetProductCatalogEndpoint.ReadAsync(new(Query: code.ToLowerInvariant()), read, Store, Cancellation);
        Assert.Equal(id, Assert.Single(codeMatch.Items).ProductId);
    }

    [Fact]
    public async Task FreshnessCannotBorrowProgressCommittedAfterReadingBegins()
    {
        using var daemon = await Store.BuildProjectionDaemonAsync("harborcu");
        await daemon.RebuildProjectionAsync<DepositProduct>(Cancellation);
        var id = Guid.NewGuid();
        var prefix = $"PROGRESS-{id:N}";
        using var read = Store.QuerySession("harborcu");
        var proxy = QueryRace.Wrap(read, async () =>
        {
            using var write = Store.LightweightSession("harborcu");
            write.Events.StartStream<DepositProduct>(id, new ProductDrafted(prefix));
            await write.SaveChangesAsync(Cancellation);
            await daemon.RebuildProjectionAsync<DepositProduct>(Cancellation);
        });
        var page = await GetProductCatalogEndpoint.ReadAsync(new(Query: prefix), proxy, Store, Cancellation);
        Assert.Equal(id, Assert.Single(page.Items).ProductId);
        Assert.False(page.Freshness.IsFresh);
        Assert.True(page.Freshness.ProjectionPosition < page.Freshness.TargetPosition);
        var fresh = await GetProductCatalogEndpoint.ReadAsync(new(Query: prefix), read, Store, Cancellation);
        Assert.True(fresh.Freshness.IsFresh);
    }

    [Fact]
    public async Task LegacyDraftReceiptStillReplaysWithoutInventingMetadata()
    {
        var id = Guid.NewGuid();
        var receipt = Guid.NewGuid().ToString("N");
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<DepositProduct>(id, new ProductDrafted("Legacy replay"));
            write.Insert(new ProductDraftIdempotency(receipt, "Legacy replay", id));
            await write.SaveChangesAsync(Cancellation);
        }
        Assert.Equal(id, (await InvokeAsync(new DraftProduct(Guid.NewGuid(), "Legacy replay", receipt))).ProductId);
        using var read = Store.QuerySession("demobank");
        Assert.Single(await read.Events.FetchStreamAsync(id, token: Cancellation));
        Assert.Null((await read.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation))!.ProductType);
    }

    [Fact]
    public async Task PublicationOutboxIsAtomicWithEventAppendAndReplayDoesNotPublishTwice()
    {
        var id = Guid.NewGuid();
        var code = $"OUT-{id:N}"[..20].ToUpperInvariant();
        await InvokeAsync(new DraftProduct(id, "Outbox test", null, "Checking", code));
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.Append(id, new ProductTermsDefined(1, Terms(new(2026, 1, 1))));
            await write.SaveChangesAsync(Cancellation);
        }
        await using var connection = new NpgsqlConnection(fixture.Connection("products-demobank"));
        await connection.OpenAsync(Cancellation);
        var schema = fixture.Schema;
        await using (var failure = new NpgsqlCommand($"""
            create function "{schema}".reject_publication() returns trigger language plpgsql as $$
            begin
                if NEW.stream_id = '{id:D}'::uuid and NEW.type = 'product_version_published' then
                    raise exception 'synthetic Products publication transaction failure';
                end if;
                return NEW;
            end; $$;
            create trigger slice3_reject_publication before insert on "{schema}".mt_events
                for each row execute function "{schema}".reject_publication();
            """, connection)) await failure.ExecuteNonQueryAsync(Cancellation);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => InvokeAsync(new PublishProductVersion(id, 1)));
            using var read = Store.QuerySession("demobank");
            Assert.False((await read.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation))!.Versions[0].Published);
            await using var outgoing = new NpgsqlCommand($"""
                select count(*) from "{schema}".wolverine_outgoing_envelopes
                where message_type = 'CoreBanking.Contracts.V1.ProductDisplayMetadataPublishedV1'
                and convert_from(body, 'UTF8') like '%{id:D}%'
                """, connection);
            Assert.Equal(0L, await outgoing.ExecuteScalarAsync(Cancellation));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"""
                drop trigger slice3_reject_publication on "{schema}".mt_events;
                drop function "{schema}".reject_publication();
                """, connection);
            await drop.ExecuteNonQueryAsync(Cancellation);
        }
        var tracked = await fixture.Host.TrackActivity().Timeout(TimeSpan.FromSeconds(10))
            .ExecuteAndWaitAsync(_ => InvokeAsync(new PublishProductVersion(id, 1)));
        var metadata = tracked.Sent.SingleEnvelope<ProductDisplayMetadataPublishedV1>();
        Assert.Equal("demobank", metadata.TenantId);
        Assert.Equal("CoreBanking.Products.Service", metadata.Headers["publisher"]);
        Assert.Equal($"{id:D}/1", metadata.Headers["source_event_id"]);
        Assert.Equal(id, tracked.Sent.SingleMessage<ProductVersionPublishedV1>().ProductId);
        using var final = Store.QuerySession("demobank");
        Assert.Single((await final.Events.FetchStreamAsync(id, token: Cancellation)).Select(e => e.Data).OfType<ProductVersionPublished>());
        var replay = await fixture.Host.TrackActivity().Timeout(TimeSpan.FromSeconds(10))
            .ExecuteAndWaitAsync(_ => InvokeAsync(new PublishProductVersion(id, 1)));
        Assert.Empty(replay.Sent.AllMessages());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentDraftReplayReturnsOneProductAndRejectsChangedMetadata(bool changedMetadata)
    {
        var id = Guid.NewGuid();
        var key = Guid.NewGuid().ToString("N");
        var code = $"KEY-{id:N}"[..20].ToUpperInvariant();
        var first = new DraftProduct(id, "Same request", key, "Checking", code);
        var loser = changedMetadata ? first with { ProductType = "Savings" } : first;
        var listener = new SaveRace(id, () => InvokeAsync(first));
        ((StoreOptions)Store.Options).Listeners.Add(listener);
        try
        {
            Assert.Equal(changedMetadata ? 409 : 201, (await InvokeAsync(loser)).Status);
            Assert.True(listener.Fired);
        }
        finally { ((StoreOptions)Store.Options).Listeners.Remove(listener); }
        using var read = Store.QuerySession("demobank");
        Assert.Equal(2, (await read.Events.FetchStreamAsync(id, token: Cancellation)).Count);
        Assert.Equal("Checking", (await read.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation))!.ProductType);
    }

    [Fact]
    public async Task BackfillRepairsMissingReservationWithoutReclassifyingOrAppending()
    {
        var id = Guid.NewGuid();
        var code = $"FIX-{id:N}"[..20].ToUpperInvariant();
        await InvokeAsync(new DraftProduct(id, "Repair reservation", null, "Checking", code));
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Delete<ProductCodeReservation>(code);
            await write.SaveChangesAsync(Cancellation);
        }
        Assert.Equal(200, (await InvokeAsync(new AssignProductDisplayMetadata(id, "Checking", code))).Status);
        using var read = Store.QuerySession("demobank");
        Assert.Equal(id, (await read.LoadAsync<ProductCodeReservation>(code, Cancellation))!.ProductId);
        Assert.Equal(2, (await read.Events.FetchStreamAsync(id, token: Cancellation)).Count);
    }

    [Theory]
    [InlineData("ops", 200)]
    [InlineData("teller", 403)]
    [InlineData("customer-service", 403)]
    [InlineData("auditor", 403)]
    [InlineData("customer", 403)]
    public async Task OperatorBackfillIsBoundedAndOpsOnly(string role, int status)
    {
        var id = Guid.NewGuid();
        using (var write = Store.LightweightSession("harborcu"))
        {
            write.Events.StartStream<DepositProduct>(id, new ProductDrafted("Unassigned"));
            await write.SaveChangesAsync(Cancellation);
        }
        var code = $"OPS-{id:N}"[..20].ToUpperInvariant();
        await fixture.Host.Scenario(s =>
        {
            s.WithRequestHeader("test-role", role);
            s.WithRequestHeader("test-tenant", "harborcu");
            s.Post.Json(new ProductMetadataBackfillRequest([new(id, "Savings", code)]))
                .ToUrl("/api/tenants/harborcu/products/display-metadata/backfill");
            s.StatusCodeShouldBe(status);
        });
        using var read = Store.QuerySession("harborcu");
        var product = (await read.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation))!;
        Assert.Equal(role == "ops" ? "Savings" : null, product.ProductType);
        await fixture.Host.Scenario(s =>
        {
            s.WithRequestHeader("test-role", "ops");
            s.Post.Json(new ProductMetadataBackfillRequest([]))
                .ToUrl("/api/tenants/demobank/products/display-metadata/backfill");
            s.StatusCodeShouldBe(400);
        });
    }

    [Fact]
    public async Task HttpMetadataPublicationRelaysTheSameActorAndTenantAsEconomicPublication()
    {
        var id = Guid.NewGuid();
        var code = $"HTTP-{id:N}"[..20].ToUpperInvariant();
        await InvokeAsync(new DraftProduct(id, "HTTP provenance", null, "Savings", code), "harborcu");
        using (var write = Store.LightweightSession("harborcu"))
        {
            write.Events.Append(id, new ProductTermsDefined(1, Terms(new(2026, 1, 1))));
            await write.SaveChangesAsync(Cancellation);
        }
        var tracked = await fixture.Host.TrackActivity().Timeout(TimeSpan.FromSeconds(10)).ExecuteAndWaitAsync(_ =>
            fixture.Host.Scenario(s =>
            {
                s.WithRequestHeader("test-role", "ops");
                s.WithRequestHeader("test-tenant", "harborcu");
                s.Post.Url($"/api/tenants/harborcu/products/{id}/versions/1/publish");
                s.StatusCodeShouldBe(200);
            }));
        var metadata = tracked.Sent.SingleEnvelope<ProductDisplayMetadataPublishedV1>();
        var economic = tracked.Sent.SingleEnvelope<ProductVersionPublishedV1>();
        Assert.Equal("harborcu", metadata.TenantId);
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher", "source_event_id" })
            Assert.Equal(economic.Headers[key], metadata.Headers[key]);
        Assert.Equal("human", metadata.Headers["actor_kind"]);
        Assert.Equal("synthetic-ops", metadata.Headers["actor_id"]);
        Assert.Equal("http://localhost:18080/realms/harborcu", metadata.Headers["issuer"]);
        Assert.False(metadata.Headers.ContainsKey("service_token"));
    }

    public class QueryRace : DispatchProxy
    {
        private IQuerySession _session = null!;
        private Func<Task>? _commit;
        public static IQuerySession Wrap(IQuerySession session, Func<Task> commit)
        {
            var proxy = Create<IQuerySession, QueryRace>();
            var state = (QueryRace)(object)proxy;
            state._session = session;
            state._commit = commit;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "Query" && _commit is { } commit)
            {
                _commit = null;
                commit().GetAwaiter().GetResult();
            }
            return method.Invoke(_session, args);
        }
    }

    public sealed class SaveRace(Guid productId, Func<Task<ProductCommandResult>> commit) : Marten.DocumentSessionListenerBase
    {
        public bool Fired { get; private set; }
        public override async Task BeforeSaveChangesAsync(IDocumentSession session, CancellationToken token)
        {
            if (Fired || !session.PendingChanges.Streams().Any(s => s.Id == productId)) return;
            Fired = true;
            await commit();
        }
    }

    public class MetadataContext : DispatchProxy
    {
        public List<(object Message, DeliveryOptions Options)> Published { get; } = [];
        public static IMessageContext Create() => Create<IMessageContext, MetadataContext>();
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_TenantId" => "demobank", "get_CorrelationId" => "11111111-1111-1111-1111-111111111111",
            "get_Envelope" => null, "PublishAsync" => Capture(args!),
            _ => throw new NotSupportedException(method?.Name)
        };
        private ValueTask Capture(object?[] args)
        {
            Published.Add((args[0]!, (DeliveryOptions)args[1]!));
            return ValueTask.CompletedTask;
        }
    }
}

public sealed class ProductMetadataInvariantTests
{
    [Theory]
    [InlineData("Checking", "AB", true)]
    [InlineData("Savings", "SAVE-123", true)]
    [InlineData("Savings", "lower", false)]
    [InlineData("Checking", "A", false)]
    [InlineData("Loan", "ABC", false)]
    [InlineData(null, "ABC", false)]
    [InlineData("Checking", null, false)]
    [InlineData("Checking", "ABCDEFGHIJKLMNOPQRSTU", false)]
    [InlineData("Checking", "A_B", false)]
    public void MetadataValidationIsExplicit(string? type, string? code, bool valid) =>
        Assert.Equal(valid, ProductDisplayMetadata.IsValid(type, code));

    [Fact]
    public void DuplicateOlderAndConflictingMetadataAreHandledWithoutEconomicMutation()
    {
        var product = new DepositProduct();
        product.Apply(new ProductDrafted("Legacy"));
        Assert.Null(product.ProductType);
        Assert.Null(product.FriendlyCode);
        product.Apply(new ProductDisplayMetadataAssigned("Checking", "NEW-CODE", 2));
        product.Apply(new ProductDisplayMetadataAssigned("Checking", "NEW-CODE", 2));
        product.Apply(new ProductDisplayMetadataAssigned("Savings", "OLD-CODE", 1));
        Assert.Equal("Checking", product.ProductType);
        Assert.Equal("NEW-CODE", product.FriendlyCode);
        Assert.Equal(2, product.MetadataRevision);
        Assert.Throws<InvalidOperationException>(() => product.Apply(new ProductDisplayMetadataAssigned("Savings", "CONFLICT", 2)));
        Assert.Empty(product.Versions);
    }

    [Fact]
    public void MetadataUsesTheProvisionedNativeBrokerPublisherIdentity()
    {
        var mapper = new RabbitMqServiceIdentityMapper(new NativeMapper(), "products-service");
        var properties = new BasicProperties();
        mapper.MapEnvelopeToOutgoing(new Envelope(new ProductDisplayMetadataPublishedV1("demobank", Guid.NewGuid(),
            Guid.NewGuid(), 1, "Display", "Checking", "CODE", 1)), properties);
        Assert.Equal("products-service", properties.UserId);
    }

    [Theory]
    [InlineData("CoreBanking.Products.Service.Features.AssignProductDisplayMetadata")]
    [InlineData("CoreBanking.Products.Service.Features.RepublishProductDisplayMetadata")]
    public void BrokerCannotInjectNewLocalMetadataCommands(string type)
    {
        var envelope = new Envelope { MessageType = type, TenantId = "demobank" };
        envelope.Headers["service_token"] = "synthetic-invalid-token";
        new RabbitMqServiceIdentityMapper(new NativeMapper(), "products-service")
            .MapIncomingToEnvelope(envelope, new BasicProperties());
        Assert.Null(envelope.TenantId);
        Assert.Equal("demobank", envelope.Headers["rejected-tenant-id"]);
        Assert.Equal(typeof(RejectedProductCommand).FullName, envelope.MessageType);
        Assert.False(envelope.Headers.ContainsKey("service_token"));
    }

    private sealed class NativeMapper : IRabbitMqEnvelopeMapper
    {
        public void MapEnvelopeToOutgoing(Envelope envelope, IBasicProperties outgoing) { }
        public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming) { }
    }

    [Theory]
    [InlineData("?status=bad")]
    [InlineData("?status=1")]
    [InlineData("?page=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?page=2147483647&pageSize=100")]
    [InlineData("?query=a")]
    [InlineData("?status=all&status=retired")]
    [InlineData("?unexpected=true")]
    public void InvalidCatalogQueriesAreRejected(string query)
    {
        var http = new DefaultHttpContext();
        http.Request.QueryString = new(query);
        Assert.False(GetProductCatalogEndpoint.TryParse(http.Request.Query, out _));
    }
}
