using System.Net;
using System.Text.Json;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class ProductCatalogTests(AspireFixture fixture)
{
    private static readonly DateOnly Boundary = new(2026, 10, 20);

    [Fact]
    public async Task ProductDraftHttpRequestWithMetadataCreatesAndReplaysTheSameProductId()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var products = new ProductProbe(fixture);
        var request = new
        {
            name = SyntheticTestData.NewUniqueResourceName("portal-product"),
            productType = "Savings",
            friendlyCode = $"PORTAL-{Guid.NewGuid():N}"[..20].ToUpperInvariant()
        };
        var idempotencyKey = $"portal-product-{Guid.NewGuid():N}";
        const string path = "/api/tenants/demobank/products";

        using var first = await products.SendAsync(HttpMethod.Post, path, ops, request, idempotencyKey);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var created = JsonDocument.Parse(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var productId = created.RootElement.GetProperty("productId").GetGuid();
        Assert.NotEqual(Guid.Empty, productId);

        using var replay = await products.SendAsync(HttpMethod.Post, path, ops, request, idempotencyKey);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        using var replayed = JsonDocument.Parse(await replay.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(productId, replayed.RootElement.GetProperty("productId").GetGuid());
        Assert.Equal(0, replayed.RootElement.GetProperty("productVersion").GetInt32());
    }

    [Fact]
    public async Task ProductLifecyclePublishesImmutableVersionsOnlyOnEffectiveDates()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var products = new ProductProbe(fixture);
        var productId = await products.CreateDraftAsync("demobank", ops);
        using (var newDraft = await products.SendAsync(HttpMethod.Get,
                   $"/api/tenants/demobank/products/{productId:D}", ops))
        {
            Assert.Equal(HttpStatusCode.OK, newDraft.StatusCode);
            using var draftDetail = await JsonDocument.ParseAsync(
                await newDraft.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Empty(ProductProbe.GetProperty(draftDetail.RootElement, "versions").EnumerateArray());
        }
        var firstDate = Boundary.AddDays(-1);
        var initialTerms = ProductTerms.Default;
        var version1 = await products.DefineVersionAsync("demobank", ops, productId, firstDate, initialTerms);
        Assert.Equal(1, version1);

        using (var beforePublication = await products.SendAsync(HttpMethod.Get,
                   $"/api/tenants/demobank/products/{productId:D}", ops))
        {
            Assert.Equal(HttpStatusCode.OK, beforePublication.StatusCode);
            using var detail = await JsonDocument.ParseAsync(await beforePublication.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken), cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(ProductProbe.GetProperty(detail.RootElement.GetProperty("versions")[0], "published").GetBoolean());
        }

        await products.PublishAsync("demobank", ops, productId, version1);
        await products.PublishAsync("demobank", ops, productId, version1);
        await products.WaitForCatalogContainsAsync("demobank", ops, firstDate, productId, version1);
        using (var published = await products.CatalogAsync("demobank", ops, firstDate))
        {
            var product = Assert.Single(ReadProducts(published), version => ProductId(version) == productId);
            Assert.Equal(version1, ProductVersion(product));
            Assert.Equal(firstDate, EffectiveFrom(product));
            Assert.Equal(initialTerms.Currency, ProductProbe.GetProperty(ProductProbe.GetProperty(product, "terms"), "currency").GetString());
        }

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var sameDate = await products.SendAsync(HttpMethod.Post,
                $"/api/tenants/demobank/products/{productId:D}/versions", ops,
                TermsRequest(firstDate, initialTerms with { AnnualInterestRate = 0.04m }));
            Assert.Equal(HttpStatusCode.Conflict, sameDate.StatusCode);
            using var earlierDate = await products.SendAsync(HttpMethod.Post,
                $"/api/tenants/demobank/products/{productId:D}/versions", ops,
                TermsRequest(firstDate.AddDays(-1), initialTerms with { AnnualInterestRate = 0.04m }));
            Assert.Equal(HttpStatusCode.Conflict, earlierDate.StatusCode);
            using var edit = await products.SendAsync(HttpMethod.Put,
                $"/api/tenants/demobank/products/{productId:D}/versions/{version1}", ops,
                TermsRequest(firstDate, initialTerms with { AnnualInterestRate = 0.04m }));
            Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        });

        var secondDate = firstDate.AddDays(1);
        var revisedTerms = initialTerms with { AnnualInterestRate = 0.04m, RoundingPolicy = "AwayFromZero" };
        var version2 = await products.DefineVersionAsync("demobank", ops, productId, secondDate, revisedTerms);
        Assert.Equal(version1 + 1, version2);
        await products.PublishAsync("demobank", ops, productId, version2);
        await products.WaitForCatalogContainsAsync("demobank", ops, secondDate, productId, version2);
        using (var dayBefore = await products.CatalogAsync("demobank", ops, firstDate.AddDays(-1)))
            Assert.DoesNotContain(ReadProducts(dayBefore), version => ProductId(version) == productId);
        using (var exactBoundary = await products.CatalogAsync("demobank", ops, secondDate))
        {
            var selected = Assert.Single(ReadProducts(exactBoundary), version => ProductId(version) == productId);
            Assert.Equal(version2, ProductVersion(selected));
            Assert.Equal(revisedTerms.AnnualInterestRate,
                ProductProbe.GetProperty(ProductProbe.GetProperty(selected, "terms"), "annualInterestRate").GetDecimal());
        }
        using (var dayAfter = await products.CatalogAsync("demobank", ops, secondDate.AddDays(1)))
            Assert.Equal(version2, ProductVersion(Assert.Single(ReadProducts(dayAfter), version => ProductId(version) == productId)));
    }

    [Theory]
    [InlineData("currency")]
    [InlineData("rate-below-range")]
    [InlineData("rate-above-range")]
    [InlineData("day-count")]
    [InlineData("rounding")]
    [InlineData("negative-fee")]
    [InlineData("duplicate-fee-code")]
    [InlineData("empty-fee-code")]
    public async Task InvalidProductTermsAreRejectedWithoutPersistingAProductVersion(string invalidTerm)
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var products = new ProductProbe(fixture);
        var productId = await products.CreateDraftAsync("demobank", ops);
        var terms = InvalidTerms(invalidTerm);

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var response = await products.SendAsync(HttpMethod.Post,
                $"/api/tenants/demobank/products/{productId:D}/versions", ops, TermsRequest(Boundary, terms));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        });
    }

    [Theory]
    [InlineData("USD", 0)]
    [InlineData("CAD", 1)]
    [InlineData("EUR", 0.25)]
    [InlineData("USD", 1)]
    public async Task SupportedCurrenciesAndInclusiveRateBoundariesAreAccepted(string currency, double rate)
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var products = new ProductProbe(fixture);
        var productId = await products.CreateDraftAsync("demobank", ops);
        var terms = ProductTerms.Default with { Currency = currency, AnnualInterestRate = (decimal)rate };
        var version = await products.DefineVersionAsync("demobank", ops, productId, Boundary, terms);
        Assert.Equal(1, version);
    }

    [Fact]
    public async Task CatalogUsesExplicitBusinessDateAndExcludesDraftFutureRetiredAndOtherTenantProducts()
    {
        var identity = new IdentityProbe(fixture);
        var demoOps = await identity.TokenAsync("demobank", "ops");
        var harborOps = await identity.TokenAsync("harborcu", "ops");
        var products = new ProductProbe(fixture);
        var effective = await products.CreatePublishedAsync("demobank", demoOps, Boundary);
        var future = await products.CreatePublishedAsync("demobank", demoOps, Boundary.AddDays(1));
        var draftId = await products.CreateDraftAsync("demobank", demoOps);
        var retired = await products.CreatePublishedAsync("demobank", demoOps, Boundary.AddDays(-1));
        await products.RetireAsync("demobank", demoOps, retired.ProductId);

        using (var dayBefore = await products.CatalogAsync("demobank", demoOps, Boundary.AddDays(-1)))
        {
            var rows = ReadProducts(dayBefore);
            Assert.DoesNotContain(rows, row => ProductId(row) == effective.ProductId);
            Assert.DoesNotContain(rows, row => ProductId(row) == future.ProductId);
            Assert.DoesNotContain(rows, row => ProductId(row) == draftId);
            Assert.DoesNotContain(rows, row => ProductId(row) == retired.ProductId);
        }
        using (var exactDay = await products.CatalogAsync("demobank", demoOps, Boundary))
        {
            var rows = ReadProducts(exactDay);
            Assert.Contains(rows, row => ProductId(row) == effective.ProductId);
            Assert.DoesNotContain(rows, row => ProductId(row) == future.ProductId);
            Assert.DoesNotContain(rows, row => ProductId(row) == draftId);
            Assert.DoesNotContain(rows, row => ProductId(row) == retired.ProductId);
        }
        using (var dayAfter = await products.CatalogAsync("demobank", demoOps, Boundary.AddDays(1)))
        {
            var rows = ReadProducts(dayAfter);
            Assert.Contains(rows, row => ProductId(row) == effective.ProductId);
            Assert.Contains(rows, row => ProductId(row) == future.ProductId);
            Assert.DoesNotContain(rows, row => ProductId(row) == retired.ProductId);
        }

        using (var foreignCatalog = await products.CatalogAsync("harborcu", harborOps, Boundary.AddDays(1)))
            Assert.DoesNotContain(ReadProducts(foreignCatalog), row => ProductId(row) == effective.ProductId);
        using var crossTenantDetail = await products.SendAsync(HttpMethod.Get,
            $"/api/tenants/harborcu/products/{effective.ProductId:D}", demoOps);
        Assert.Equal(HttpStatusCode.Forbidden, crossTenantDetail.StatusCode);
        using var otherTenantProduct = await products.SendAsync(HttpMethod.Get,
            $"/api/tenants/harborcu/products/{effective.ProductId:D}", harborOps);
        Assert.Equal(HttpStatusCode.NotFound, otherTenantProduct.StatusCode);
    }

    [Fact]
    public async Task CatalogAndDetailsEnforceProductRoleMatrix()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var productProbe = new ProductProbe(fixture);
        var product = await productProbe.CreatePublishedAsync("demobank", ops, Boundary);

        foreach (var role in new[] { "ops", "teller", "customer-service", "auditor" })
        {
            var token = await identity.TokenAsync("demobank", role);
            using var catalog = await productProbe.SendAsync(HttpMethod.Get,
                $"/api/tenants/demobank/products?asOf={Boundary:yyyy-MM-dd}", token);
            Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
            using var detail = await productProbe.SendAsync(HttpMethod.Get,
                $"/api/tenants/demobank/products/{product.ProductId:D}", token);
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        }

        var customer = await identity.TokenAsync("demobank", "customer");
        using (var customerCatalog = await productProbe.SendAsync(HttpMethod.Get,
                   $"/api/tenants/demobank/products?asOf={Boundary:yyyy-MM-dd}", customer))
            Assert.Equal(HttpStatusCode.Forbidden, customerCatalog.StatusCode);
        using (var customerDetail = await productProbe.SendAsync(HttpMethod.Get,
                   $"/api/tenants/demobank/products/{product.ProductId:D}", customer))
            Assert.Equal(HttpStatusCode.Forbidden, customerDetail.StatusCode);

        using (var anonymousRead = await productProbe.SendAsync(HttpMethod.Get,
                   $"/api/tenants/demobank/products?asOf={Boundary:yyyy-MM-dd}"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousRead.StatusCode);

        foreach (var role in new[] { "teller", "customer-service", "auditor", "customer" })
        {
            var token = await identity.TokenAsync("demobank", role);
            await identity.AssertDeniedWithoutWritesAsync(async () =>
            {
                using var create = await productProbe.SendAsync(HttpMethod.Post,
                    "/api/tenants/demobank/products", token, new { name = $"Denied {role}" });
                Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
            });
        }

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var anonymousRead = await productProbe.SendAsync(HttpMethod.Get,
                $"/api/tenants/demobank/products?asOf={Boundary:yyyy-MM-dd}");
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousRead.StatusCode);
            using var anonymousWrite = await productProbe.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/products", body: new { name = "Anonymous draft" });
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousWrite.StatusCode);
        });
    }


    [Fact]
    public async Task CatalogRequiresAnExplicitValidIsoBusinessDate()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var products = new ProductProbe(fixture);
        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var missing = await products.SendAsync(HttpMethod.Get, "/api/tenants/demobank/products", ops);
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            using var nonIso = await products.SendAsync(HttpMethod.Get,
                "/api/tenants/demobank/products?asOf=2026-2-3", ops);
            Assert.Equal(HttpStatusCode.BadRequest, nonIso.StatusCode);
            using var impossible = await products.SendAsync(HttpMethod.Get,
                "/api/tenants/demobank/products?asOf=2026-02-30", ops);
            Assert.Equal(HttpStatusCode.BadRequest, impossible.StatusCode);
            using var timestamp = await products.SendAsync(HttpMethod.Get,
                "/api/tenants/demobank/products?asOf=2026-10-20T23%3A00%3A00-07%3A00", ops);
            Assert.Equal(HttpStatusCode.BadRequest, timestamp.StatusCode);
        });
    }

    private static ProductTerms InvalidTerms(string caseName) => caseName switch
    {
        "currency" => ProductTerms.Default with { Currency = "GBP" },
        "rate-below-range" => ProductTerms.Default with { AnnualInterestRate = -0.0001m },
        "rate-above-range" => ProductTerms.Default with { AnnualInterestRate = 1.0001m },
        "day-count" => ProductTerms.Default with { DayCountConvention = "Thirty360" },
        "rounding" => ProductTerms.Default with { RoundingPolicy = "HalfUp" },
        "negative-fee" => ProductTerms.Default with { FeeRules = [new ProductFeeRule("fee", -0.01m)] },
        "duplicate-fee-code" => ProductTerms.Default with { FeeRules = [new ProductFeeRule("fee", 0), new ProductFeeRule("fee", 1)] },
        "empty-fee-code" => ProductTerms.Default with { FeeRules = [new ProductFeeRule(" ", 0)] },
        _ => throw new ArgumentOutOfRangeException(nameof(caseName))
    };

    private static object TermsRequest(DateOnly effectiveFrom, ProductTerms terms) => new
    {
        effectiveFrom,
        currency = terms.Currency,
        annualInterestRate = terms.AnnualInterestRate,
        feeRules = terms.FeeRules,
        dayCountConvention = terms.DayCountConvention,
        roundingPolicy = terms.RoundingPolicy
    };

    private static Guid ProductId(JsonElement version) => ProductProbe.GetProperty(version, "productId").GetGuid();
    private static int ProductVersion(JsonElement version) => ProductProbe.GetProperty(version, "productVersion").GetInt32();
    private static DateOnly EffectiveFrom(JsonElement version) => DateOnly.Parse(ProductProbe.GetProperty(ProductProbe.GetProperty(version, "terms"), "effectiveFrom").GetString()!);

    private static JsonElement[] ReadProducts(JsonDocument document)
    {
        if (document.RootElement.ValueKind == JsonValueKind.Array)
            return document.RootElement.EnumerateArray().ToArray();
        foreach (var property in document.RootElement.EnumerateObject())
            if (property.Value.ValueKind == JsonValueKind.Array)
                return property.Value.EnumerateArray().ToArray();
        throw new InvalidOperationException("Product catalog response did not contain a product array.");
    }
}
