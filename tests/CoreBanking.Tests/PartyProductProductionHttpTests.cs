using Alba;
using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Features;
using CoreBanking.Party.Api.Persistence;
using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Features;
using CoreBanking.Products.Service.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Wolverine;
using Wolverine.Tracking;
using Xunit;
using ProductionProductTerms = CoreBanking.Products.Service.Domain.ProductTerms;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PartyProductProductionHttpTests(AspireFixture fixture, PartyProductProductionHttpFixture contexts)
    : IClassFixture<PartyProductProductionHttpFixture>
{
    private readonly IdentityProbe _identity = new(fixture);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private static string PartyPath(string tenant) => $"/api/tenants/{tenant}/parties";
    private static string ProductPath(string tenant) => $"/api/tenants/{tenant}/products";
    private static string OtherBank(string tenant) => tenant == "demobank" ? "harborcu" : "demobank";
    private static ProductionProductTerms Terms => new(SyntheticTestData.BusinessDate, "USD", 0.025m, [], "Actual365", "ToEven");
    private static PartyProfileData Profile(string tenant) => new("person", $"SYNTHETIC {tenant} HTTP profile");
    private static RegisterPartyRequest Registration(string tenant, Guid id) =>
        new(SyntheticTestData.PartyName(id, true), SyntheticTestData.PartyDocument(id, true), id, Profile(tenant));

    [Fact]
    public void ProductionStartupRegistersBothContextsReadinessPersistenceAndOnlyDefinedRoutes()
    {
        Assert.Contains(contexts.Party.Services.GetServices<IHostedService>(),
            service => service is CoreBanking.Party.Api.Identity.BankRealmReadiness);
        Assert.Contains(contexts.Products.Services.GetServices<IHostedService>(),
            service => service is CoreBanking.Products.Service.Identity.BankRealmReadiness);
        foreach (var host in new[] { contexts.Party, contexts.Products })
            Assert.Equal(contexts.Schema, host.DocumentStore().Options.DatabaseSchemaName);
        var partyRoutes = Routes(contexts.Party);
        foreach (var route in new[] { "/api/tenants/{tenantId}/parties",
                     "/api/tenants/{tenantId}/parties/{partyId}/onboarding",
                     "/api/tenants/{tenantId}/parties/{partyId}/profile",
                     "/api/tenants/{tenantId}/parties/{partyId}/kyc" })
            Assert.Contains(route, partyRoutes);
        Assert.DoesNotContain("/api/parties", partyRoutes);
        var productRoutes = Routes(contexts.Products);
        foreach (var route in new[] { "/api/tenants/{tenantId}/products",
                     "/api/tenants/{tenantId}/products/{productId}",
                     "/api/tenants/{tenantId}/products/{productId}/versions",
                     "/api/tenants/{tenantId}/products/{productId}/versions/{productVersion}/publish",
                     "/api/tenants/{tenantId}/products/{productId}/retire" })
            Assert.Contains(route, productRoutes);
        Assert.DoesNotContain("/api/products", productRoutes);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task PartyRegistrationProfileReplacementAndKycPersistInOnlyTheAuthenticatedBank(string tenant)
    {
        var token = await _identity.TokenAsync(tenant, "customer-service");
        var customer = await _identity.TokenAsync(tenant, "customer");
        var id = Guid.Parse(new JsonWebToken(customer).GetClaim("party_id").Value);
        var path = $"{PartyPath(tenant)}/{id}";
        var registered = await TrackedPartyAsync(() =>
            SendAsync(contexts.Party, "POST", PartyPath(tenant), token, 201, Registration(tenant, id)));
        Assert.Equal($"{path}/onboarding", registered.Context.Response.Headers.Location.ToString());
        var result = await registered.ReadAsJsonAsync<RegisterPartyResponse>();
        Assert.NotNull(result);
        Assert.Equal(id, result.PartyId);
        Assert.False(result.AlreadyExists);
        await WaitForOnboardingAsync(tenant, id);
        using (var session = contexts.Party.DocumentStore().QuerySession(tenant))
        {
            var party = await session.Events.AggregateStreamAsync<CoreBanking.Party.Api.Domain.Party>(id, token: Cancellation);
            Assert.NotNull(party);
            Assert.Equal(result.OnboardingCaseId, party.OnboardingCaseId);
            Assert.Equal("Eligible", party.State);
            Assert.Equal(Profile(tenant), (await session.LoadAsync<PartyProfile>(id, Cancellation))!.Profile);
        }
        using (var other = contexts.Party.DocumentStore().QuerySession(OtherBank(tenant)))
            Assert.Null(await other.Events.AggregateStreamAsync<CoreBanking.Party.Api.Domain.Party>(id, token: Cancellation));

        var replacement = Profile(tenant) with { LegalName = $"SYNTHETIC {tenant} replaced" };
        var updated = await SendAsync(contexts.Party, "PUT", $"{path}/profile", token, 200,
            new UpdatePartyProfileRequest(replacement));
        Assert.Equal(replacement.LegalName, (await updated.ReadAsJsonAsync<GetPartyProfileResponse>())!.LegalName);
        using (var stored = contexts.Party.DocumentStore().QuerySession(tenant))
            Assert.Equal(replacement, (await stored.LoadAsync<PartyProfile>(id, Cancellation))!.Profile);
        await contexts.AssertNoWritesAsync(async () =>
        {
            foreach (var role in new[] { "teller", "auditor", "customer" })
            {
                var reader = role == "customer" ? customer : await _identity.TokenAsync(tenant, role);
                var read = await SendAsync(contexts.Party, "GET", $"{path}/profile", reader, 200);
                var profile = await read.ReadAsJsonAsync<GetPartyProfileResponse>();
                Assert.Equal(id, profile!.PartyId);
                Assert.Equal(replacement.LegalName, profile.LegalName);
                Assert.Empty(profile.TaxIdentifiers);
            }
            var onboarding = await SendAsync(contexts.Party, "GET", $"{path}/onboarding", token, 200);
            var status = await onboarding.ReadAsJsonAsync<GetOnboardingStatusResponse>();
            Assert.Equal(id, status!.PartyId);
            Assert.Equal(result.OnboardingCaseId, status.OnboardingCaseId);
            Assert.Equal("Eligible", status.State);
        });
        await TrackedPartyAsync(() => SendAsync(contexts.Party, "POST", $"{path}/kyc", token, 202));
        await WaitForOnboardingAsync(tenant, id);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task PartyPolicyAndTenantBoundariesRejectBeforeBusinessEventOrOutboxWrites(string tenant)
    {
        var teller = await _identity.TokenAsync(tenant, "teller");
        var auditor = await _identity.TokenAsync(tenant, "auditor");
        var customer = await _identity.TokenAsync(tenant, "customer");
        var ops = await _identity.TokenAsync(tenant, "ops");
        var id = Guid.NewGuid();
        var path = $"{PartyPath(tenant)}/{id}";
        await contexts.AssertNoWritesAsync(async () =>
        {
            foreach (var (verb, suffix, body) in PartyOperations(tenant, id))
            {
                await SendAsync(contexts.Party, verb, suffix, null, 401, body);
                await SendAsync(contexts.Party, verb, suffix, TamperSignature(teller), 401, body);
                await SendAsync(contexts.Party, verb, suffix, ops, 403, body);
                await SendAsync(contexts.Party, verb, suffix.Replace(tenant, OtherBank(tenant)), teller, 403, body);
                await SendAsync(contexts.Party, verb, suffix.Replace(tenant, "unknown-bank"), teller, 403, body);
            }
            await SendAsync(contexts.Party, "POST", PartyPath(tenant), auditor, 403, Registration(tenant, id));
            await SendAsync(contexts.Party, "PUT", $"{path}/profile", auditor, 403, new UpdatePartyProfileRequest(Profile(tenant)));
            await SendAsync(contexts.Party, "POST", $"{path}/kyc", auditor, 403);
            await SendAsync(contexts.Party, "GET", $"{path}/profile", customer, 403);
            await SendAsync(contexts.Party, "GET", $"{path}/onboarding", customer, 403);
            await SendAsync(contexts.Party, "POST", PartyPath(tenant), customer, 403, Registration(tenant, id));
            await SendAsync(contexts.Party, "PUT", $"{path}/profile", customer, 403, new UpdatePartyProfileRequest(Profile(tenant)));
            await SendAsync(contexts.Party, "POST", $"{path}/kyc", customer, 403);
            await SendAsync(contexts.Party, "GET", "/api/parties", teller, 404);
        });
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task PartyMissingInvalidAndDuplicateCommandsLeavePersistedStateUnchanged(string tenant)
    {
        var token = await _identity.TokenAsync(tenant, "teller");
        var id = Guid.NewGuid();
        await TrackedPartyAsync(() => SendAsync(contexts.Party, "POST", PartyPath(tenant), token, 201, Registration(tenant, id)));
        await WaitForOnboardingAsync(tenant, id);
        var missing = Guid.NewGuid();
        await contexts.AssertNoWritesAsync(async () =>
        {
            var duplicate = await SendAsync(contexts.Party, "POST", PartyPath(tenant), token, 409, Registration(tenant, id));
            Assert.Equal("Party is already registered.", (await duplicate.ReadAsJsonAsync<CommandError>())!.Error);
            await SendAsync(contexts.Party, "POST", PartyPath(tenant), token, 400,
                Registration(tenant, Guid.Empty));
            await SendAsync(contexts.Party, "POST", PartyPath(tenant), token, 400,
                new RegisterPartyRequest("not synthetic", "not a demo", missing));
            var invalidKey = await SendAsync(contexts.Party, "POST", PartyPath(tenant), token, 400,
                Registration(tenant, missing), idempotencyKey: "invalid key");
            Assert.Equal("Idempotency-Key must contain 1–128 printable ASCII characters.",
                (await invalidKey.ReadAsJsonAsync<CommandError>())!.Error);
            foreach (var bank in new[] { tenant, OtherBank(tenant) })
            {
                var reader = bank == tenant ? token : await _identity.TokenAsync(bank, "teller");
                var absentId = bank == tenant ? missing : id;
                var path = $"{PartyPath(bank)}/{absentId}";
                await SendAsync(contexts.Party, "GET", $"{path}/profile", reader, 404);
                await SendAsync(contexts.Party, "GET", $"{path}/onboarding", reader, 404);
                await SendAsync(contexts.Party, "POST", $"{path}/kyc", reader, 404);
                await SendAsync(contexts.Party, "PUT", $"{path}/profile", reader, 404,
                    new UpdatePartyProfileRequest(Profile(bank)));
            }
            var invalid = await SendAsync(contexts.Party, "PUT", $"{PartyPath(tenant)}/{id}/profile", token, 400,
                new UpdatePartyProfileRequest(null));
            Assert.StartsWith("application/problem+json", invalid.Context.Response.ContentType);
        });
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task ProductsDraftDefinePublishCatalogAndRetirePersistOnlyInTheirBank(string tenant)
    {
        var ops = await _identity.TokenAsync(tenant, "ops");
        var path = ProductPath(tenant);
        var name = SyntheticTestData.NewUniqueResourceName("http-product");
        var draft = await SendAsync(contexts.Products, "POST", path, ops, 201, new DraftProductRequest(name, "Checking", $"TEST-{Guid.NewGuid():N}"[..20].ToUpperInvariant()));
        var created = (await draft.ReadAsJsonAsync<ProductCommandResult>())!;
        Assert.NotEqual(Guid.Empty, created.ProductId);
        Assert.Equal(0, created.ProductVersion);
        Assert.Equal($"{path}/{created.ProductId}", draft.Context.Response.Headers.Location.ToString());
        var id = created.ProductId;
        var version = await SendAsync(contexts.Products, "POST", $"{path}/{id}/versions", ops, 201, Terms);
        Assert.Equal(1, (await version.ReadAsJsonAsync<ProductCommandResult>())!.ProductVersion);
        var published = await SendAsync(contexts.Products, "POST", $"{path}/{id}/versions/1/publish", ops, 200);
        Assert.Equal(id, (await published.ReadAsJsonAsync<ProductCommandResult>())!.ProductId);
        await WaitForProductAsync(tenant, id, false);
        using (var stored = contexts.Products.DocumentStore().QuerySession(tenant))
        {
            var product = await stored.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation);
            Assert.Equal(name, product!.Name);
            AssertTerms(Assert.Single(product.Versions).Terms);
            Assert.True(product.Versions[0].Published);
        }
        using (var other = contexts.Products.DocumentStore().QuerySession(OtherBank(tenant)))
            Assert.Null(await other.Events.AggregateStreamAsync<DepositProduct>(id, token: Cancellation));
        await contexts.AssertNoWritesAsync(async () =>
        {
            foreach (var role in new[] { "ops", "teller", "customer-service", "auditor" })
            {
                var reader = role == "ops" ? ops : await _identity.TokenAsync(tenant, role);
                var detail = await SendAsync(contexts.Products, "GET", $"{path}/{id}", reader, 200);
                var product = (await detail.ReadAsJsonAsync<DepositProduct>())!;
                Assert.Equal(id, product.Id);
                Assert.Equal(name, product.Name);
                Assert.False(product.Retired);
                Assert.True(Assert.Single(product.Versions).Published);
                var catalog = await SendAsync(contexts.Products, "GET",
                    $"{path}?asOf={Terms.EffectiveFrom:yyyy-MM-dd}", reader, 200);
                var row = Assert.Single((await catalog.ReadAsJsonAsync<ProductVersionDocument[]>())!, row => row.ProductId == id);
                Assert.Equal(1, row.ProductVersion);
                Assert.Equal(name, row.Name);
                AssertTerms(row.Terms);
                Assert.True(row.Published);
            }
            var before = await SendAsync(contexts.Products, "GET",
                $"{path}?asOf={Terms.EffectiveFrom.AddDays(-1):yyyy-MM-dd}", ops, 200);
            Assert.DoesNotContain((await before.ReadAsJsonAsync<ProductVersionDocument[]>())!, row => row.ProductId == id);
        });
        await SendAsync(contexts.Products, "POST", $"{path}/{id}/retire", ops, 200);
        await WaitForProductAsync(tenant, id, true);
        await contexts.AssertNoWritesAsync(async () =>
        {
            var catalog = await SendAsync(contexts.Products, "GET", $"{path}?asOf={Terms.EffectiveFrom:yyyy-MM-dd}", ops, 200);
            Assert.DoesNotContain((await catalog.ReadAsJsonAsync<ProductVersionDocument[]>())!, row => row.ProductId == id);
            var detail = await SendAsync(contexts.Products, "GET", $"{path}/{id}", ops, 200);
            Assert.True((await detail.ReadAsJsonAsync<DepositProduct>())!.Retired);
        });
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task ProductsRoleAndTenantDenialsPreserveBusinessEventAndOutboxState(string tenant)
    {
        var ops = await _identity.TokenAsync(tenant, "ops");
        var customer = await _identity.TokenAsync(tenant, "customer");
        var auditor = await _identity.TokenAsync(tenant, "auditor");
        var id = Guid.NewGuid();
        var path = ProductPath(tenant);
        await contexts.AssertNoWritesAsync(async () =>
        {
            foreach (var (verb, url, body) in ProductOperations(tenant, id))
            {
                await SendAsync(contexts.Products, verb, url, null, 401, body);
                await SendAsync(contexts.Products, verb, url, TamperSignature(ops), 401, body);
                await SendAsync(contexts.Products, verb, url, customer, 403, body);
                await SendAsync(contexts.Products, verb, url.Replace(tenant, OtherBank(tenant)), ops, 403, body);
                await SendAsync(contexts.Products, verb, url.Replace(tenant, "unknown-bank"), ops, 403, body);
                if (verb == "POST") await SendAsync(contexts.Products, verb, url, auditor, 403, body);
            }
            await SendAsync(contexts.Products, "GET", "/api/products", ops, 404);
        });
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task ProductsMissingInvalidAndConflictingCommandsDoNotWrite(string tenant)
    {
        var ops = await _identity.TokenAsync(tenant, "ops");
        var path = ProductPath(tenant);
        var draft = await SendAsync(contexts.Products, "POST", path, ops, 201,
            new DraftProductRequest(SyntheticTestData.NewUniqueResourceName("http-errors"), "Checking", $"TEST-{Guid.NewGuid():N}"[..20].ToUpperInvariant()));
        var id = (await draft.ReadAsJsonAsync<ProductCommandResult>())!.ProductId;
        await SendAsync(contexts.Products, "POST", $"{path}/{id}/versions", ops, 201, Terms);
        await SendAsync(contexts.Products, "POST", $"{path}/{id}/versions/1/publish", ops, 200);
        await WaitForProductAsync(tenant, id, false);
        await contexts.AssertNoWritesAsync(async () =>
        {
            var invalid = await SendAsync(contexts.Products, "POST", path, ops, 400, new DraftProductRequest(""));
            Assert.Equal("A name of 1–120 characters is required.", (await invalid.ReadAsJsonAsync<CommandError>())!.Error);
            var invalidKey = await SendAsync(contexts.Products, "POST", path, ops, 400,
                new DraftProductRequest("SYNTHETIC invalid key"), idempotencyKey: "invalid key");
            Assert.Equal("Idempotency-Key must contain 1–128 printable ASCII characters.",
                (await invalidKey.ReadAsJsonAsync<CommandError>())!.Error);
            var invalidTerms = await SendAsync(contexts.Products, "POST", $"{path}/{id}/versions", ops, 400,
                Terms with { AnnualInterestRate = -1m });
            Assert.Equal("Invalid product terms.", (await invalidTerms.ReadAsJsonAsync<CommandError>())!.Error);
            var conflict = await SendAsync(contexts.Products, "POST", $"{path}/{id}/versions", ops, 409, Terms);
            Assert.Equal("Product is retired or effective date does not strictly increase.",
                (await conflict.ReadAsJsonAsync<CommandError>())!.Error);
            await SendAsync(contexts.Products, "POST", $"{path}/{id}/versions/99/publish", ops, 404);
            foreach (var bank in new[] { tenant, OtherBank(tenant) })
            {
                var token = bank == tenant ? ops : await _identity.TokenAsync(bank, "ops");
                var absent = bank == tenant ? Guid.NewGuid() : id;
                var foreignPath = $"{ProductPath(bank)}/{absent}";
                await SendAsync(contexts.Products, "GET", foreignPath, token, 404);
                await SendAsync(contexts.Products, "POST", $"{foreignPath}/versions", token, 404, Terms);
                await SendAsync(contexts.Products, "POST", $"{foreignPath}/versions/1/publish", token, 404);
                await SendAsync(contexts.Products, "POST", $"{foreignPath}/retire", token, 404);
                var catalog = await SendAsync(contexts.Products, "GET",
                    $"{ProductPath(bank)}?asOf={Terms.EffectiveFrom:yyyy-MM-dd}", token, 200);
                if (bank != tenant)
                    Assert.DoesNotContain((await catalog.ReadAsJsonAsync<ProductVersionDocument[]>())!, row => row.ProductId == id);
            }
            foreach (var query in new[] { "", "?asOf=invalid", "?asOf=0001-01-01" })
            {
                var result = await SendAsync(contexts.Products, "GET", path + query, ops, 400);
                Assert.Equal("An explicit asOf bank business date (yyyy-MM-dd) is required.",
                    (await result.ReadAsJsonAsync<CommandError>())!.Error);
            }
        });
    }

    private async Task WaitForOnboardingAsync(string tenant, Guid id) =>
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var session = contexts.Party.DocumentStore().QuerySession(tenant);
            return (await session.LoadAsync<OnboardingStatus>(id, Cancellation))?.State == "Eligible";
        }, $"Isolated production Party onboarding projection for {tenant}");

    private async Task WaitForProductAsync(string tenant, Guid id, bool retired) =>
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var session = contexts.Products.DocumentStore().QuerySession(tenant);
            var product = await session.LoadAsync<DepositProduct>(id, Cancellation);
            return product is not null && product.Retired == retired && product.Versions.Count == 1 &&
                product.Versions[0].Published;
        }, $"Isolated production Products projection for {tenant}");

    private async Task<IScenarioResult> TrackedPartyAsync(Func<Task<IScenarioResult>> action)
    {
        IScenarioResult result = null!;
        async Task Execute() => result = await action();
        await contexts.Party.TrackActivity().Timeout(TimeSpan.FromSeconds(30)).ExecuteAndWaitAsync(_ => Execute());
        return result;
    }

    private static Task<IScenarioResult> SendAsync(IAlbaHost host, string method, string path, string? token,
        int status, object? body = null, string? idempotencyKey = null) => host.Scenario(scenario =>
    {
        if (token is not null) scenario.WithRequestHeader("Authorization", $"Bearer {token}");
        if (idempotencyKey is not null) scenario.WithRequestHeader("Idempotency-Key", idempotencyKey);
        if (method == "GET") scenario.Get.Url(path);
        else if (method == "PUT") scenario.Put.Json(body!).ToUrl(path);
        else if (body is null) scenario.Post.Url(path);
        else scenario.Post.Json(body).ToUrl(path);
        scenario.StatusCodeShouldBe(status);
    });

    private static string TamperSignature(string token)
    {
        var signature = token.LastIndexOf('.') + 1;
        return token[..signature] + (token[signature] == 'A' ? 'B' : 'A') + token[(signature + 1)..];
    }

    private static string?[] Routes(IAlbaHost host) => host.Services.GetRequiredService<EndpointDataSource>().Endpoints
        .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText).ToArray();

    private static void AssertTerms(ProductionProductTerms actual)
    {
        Assert.Equal(Terms.EffectiveFrom, actual.EffectiveFrom);
        Assert.Equal(Terms.Currency, actual.Currency);
        Assert.Equal(Terms.AnnualInterestRate, actual.AnnualInterestRate);
        Assert.Equal(Terms.DayCountConvention, actual.DayCountConvention);
        Assert.Equal(Terms.RoundingPolicy, actual.RoundingPolicy);
        Assert.Empty(actual.FeeRules);
    }

    private static (string Verb, string Path, object? Body)[] PartyOperations(string tenant, Guid id) =>
    [
        ("POST", PartyPath(tenant), Registration(tenant, id)),
        ("GET", $"{PartyPath(tenant)}/{id}/onboarding", null),
        ("GET", $"{PartyPath(tenant)}/{id}/profile", null),
        ("PUT", $"{PartyPath(tenant)}/{id}/profile", new UpdatePartyProfileRequest(Profile(tenant))),
        ("POST", $"{PartyPath(tenant)}/{id}/kyc", null)
    ];

    private static (string Verb, string Path, object? Body)[] ProductOperations(string tenant, Guid id) =>
    [
        ("POST", ProductPath(tenant), new DraftProductRequest("SYNTHETIC denied draft")),
        ("GET", $"{ProductPath(tenant)}?asOf={Terms.EffectiveFrom:yyyy-MM-dd}", null),
        ("GET", $"{ProductPath(tenant)}/{id}", null),
        ("POST", $"{ProductPath(tenant)}/{id}/versions", Terms),
        ("POST", $"{ProductPath(tenant)}/{id}/versions/1/publish", null),
        ("POST", $"{ProductPath(tenant)}/{id}/retire", null)
    ];

    public sealed record CommandError(string Error);
}
