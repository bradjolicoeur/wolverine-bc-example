using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class ProductAccountOpeningTests(AspireFixture fixture)
{
    [Fact]
    public async Task AccountOpeningStoresImmutableTermsAndUsesLaterPublishedVersionsForNewAccountsOnly()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        var teller = await identity.TokenAsync("demobank", "teller");
        var products = new ProductProbe(fixture);
        var today = ProductProbe.BusinessDate;
        var version1Terms = new ProductTerms("USD", 0.0125m,
            [new ProductFeeRule("monthly", 1.25m)], "Actual365", "ToEven");
        var productId = await products.CreateDraftAsync("demobank", ops, "Savings terms history");
        var version1 = await products.DefineVersionAsync("demobank", ops, productId, today.AddDays(-1), version1Terms);
        await products.PublishAsync("demobank", ops, productId, version1);
        await products.WaitForAvailableAsync("demobank", productId, version1);
        var selection1 = new ProductSelection(productId, version1, today.AddDays(-1));
        await using var broker = new DurabilityProbe(fixture);
        await broker.StartCaptureAsync();
        var firstAccount = await OpenAccountAsync(identity, teller, selection1, today);
        var openedMessage = await broker.CaptureAsync();
        using (var payload = JsonDocument.Parse(openedMessage["payload"]!.GetValue<string>()))
        {
            Assert.Equal(firstAccount, ProductProbe.GetProperty(payload.RootElement, "accountId").GetGuid());
            Assert.Equal("demobank", ProductProbe.GetProperty(payload.RootElement, "tenantId").GetString());
            Assert.Equal(today, DateOnly.Parse(ProductProbe.GetProperty(payload.RootElement, "businessDate").GetString()!));
            Assert.Equal(productId, FindPropertyRecursive(payload.RootElement, "productId").GetGuid());
            Assert.Equal(version1, FindPropertyRecursive(payload.RootElement, "productVersion").GetInt32());
            Assert.Equal(version1Terms.AnnualInterestRate, FindPropertyRecursive(payload.RootElement, "annualInterestRate").GetDecimal());
        }
        using var firstSnapshot = await ReadOpenedEventAsync(identity, firstAccount);
        AssertProductTerms(firstSnapshot.RootElement, productId, version1, version1Terms, today.AddDays(-1));
        await broker.WaitForJournalAsync("demobank", firstAccount);
        var journalJson = await identity.ScalarAsync("finance-demobank",
            "select data::text from mt_events where stream_id = @id", firstAccount) as string;
        Assert.NotNull(journalJson);
        using (var journal = JsonDocument.Parse(journalJson))
        {
            Assert.Equal(productId, ProductProbe.GetProperty(journal.RootElement, "productId").GetGuid());
            Assert.Equal(version1, ProductProbe.GetProperty(journal.RootElement, "productVersion").GetInt32());
            Assert.Equal(today, DateOnly.Parse(ProductProbe.GetProperty(journal.RootElement, "businessDate").GetString()!));
            var lines = ProductProbe.GetProperty(journal.RootElement, "lines").EnumerateArray().ToArray();
            Assert.Equal(2, lines.Length);
            Assert.Equal(0m, lines.Sum(line => ProductProbe.GetProperty(line, "amount").GetDecimal()));
        }
        using (var accountRead = await identity.SendAsync(HttpMethod.Get,
                   $"/api/tenants/demobank/accounts/{firstAccount}", teller))
        {
            Assert.Equal(HttpStatusCode.OK, accountRead.StatusCode);
            using var account = await accountRead.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
            AssertProductTerms(account!.RootElement, productId, version1, version1Terms, today.AddDays(-1));
            Assert.Equal(today, DateOnly.Parse(ProductProbe.GetProperty(account.RootElement, "businessDate").GetString()!));
        }

        var version2Terms = new ProductTerms("USD", 0.0375m,
            [new ProductFeeRule("monthly", 2.50m), new ProductFeeRule("opening", 0.75m)],
            "Actual360", "AwayFromZero");
        var version2 = await products.DefineVersionAsync("demobank", ops, productId, today, version2Terms);
        await products.PublishAsync("demobank", ops, productId, version2);
        await products.WaitForAvailableAsync("demobank", productId, version2);

        using (var unchanged = await ReadOpenedEventAsync(identity, firstAccount))
        {
            AssertProductTerms(unchanged.RootElement, productId, version1, version1Terms, today.AddDays(-1));
            Assert.Equal(firstSnapshot.RootElement.GetRawText(), unchanged.RootElement.GetRawText());
        }

        var latestSelection = new ProductSelection(productId, version2, today);
        var secondAccount = await OpenAccountAsync(identity, teller, latestSelection, today, omitVersion: true);
        using var secondSnapshot = await ReadOpenedEventAsync(identity, secondAccount);
        AssertProductTerms(secondSnapshot.RootElement, productId, version2, version2Terms, today);
        await broker.WaitForJournalAsync("demobank", secondAccount);

        var partyId = await EligiblePartyAsync(identity, "demobank", teller);
        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var staleVersion = await identity.SendAsync(HttpMethod.Post, "/api/tenants/demobank/accounts", teller,
                ProductProbe.AddSelection(PartyProbe.AddPartyId(
                    new { openingAmount = 14m, currency = "USD" }, partyId),
                    new ProductSelection(productId, version1, today), today));
            Assert.Equal(HttpStatusCode.BadRequest, staleVersion.StatusCode);
        });
    }

    [Fact]
    public async Task AccountOpeningRejectsMissingUnpublishedRetiredUnknownForeignAndNotYetEffectiveProductsWithoutWrites()
    {
        var identity = new IdentityProbe(fixture);
        var demoOps = await identity.TokenAsync("demobank", "ops");
        var demoTeller = await identity.TokenAsync("demobank", "teller");
        var harborOps = await identity.TokenAsync("harborcu", "ops");
        var harborTeller = await identity.TokenAsync("harborcu", "teller");
        var products = new ProductProbe(fixture);
        var today = ProductProbe.BusinessDate;
        var eligibleDemoParty = await EligiblePartyAsync(identity, "demobank", demoTeller);
        var eligibleHarborParty = await EligiblePartyAsync(identity, "harborcu", harborTeller);
        var available = await products.CreatePublishedAsync("demobank", demoOps, today);
        var unpublishedProductId = await products.CreateDraftAsync("demobank", demoOps);
        var unpublishedVersion = await products.DefineVersionAsync(
            "demobank", demoOps, unpublishedProductId, today, ProductTerms.Default);
        var retired = await products.CreatePublishedAsync("demobank", demoOps, today.AddDays(-1));
        await products.RetireAsync("demobank", demoOps, retired.ProductId);
        var future = await products.CreatePublishedAsync("demobank", demoOps, today.AddDays(1));
        var harborProduct = await products.CreatePublishedAsync("harborcu", harborOps, today);
        var unknownProductId = Guid.NewGuid();

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            using var missingProduct = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller,
                new
                {
                    openingAmount = 14m, currency = "USD", partyId = eligibleDemoParty,
                    asOf = today.ToString("yyyy-MM-dd")
                });
            Assert.Equal(HttpStatusCode.BadRequest, missingProduct.StatusCode);

            using var unknown = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller,
                OpeningRequest(unknownProductId, 1, eligibleDemoParty, today));
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

            using var unpublished = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller,
                OpeningRequest(unpublishedProductId, unpublishedVersion, eligibleDemoParty, today));
            Assert.Equal(HttpStatusCode.BadRequest, unpublished.StatusCode);

            using var currencyMismatch = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller,
                new
                {
                    openingAmount = 14m, currency = "CAD", partyId = eligibleDemoParty,
                    productId = available.ProductId, productVersion = available.ProductVersion,
                    asOf = today.ToString("yyyy-MM-dd")
                });
            Assert.Equal(HttpStatusCode.BadRequest, currencyMismatch.StatusCode);

            using var retiredProduct = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller,
                OpeningRequest(retired.ProductId, retired.ProductVersion, eligibleDemoParty, today));
            Assert.Equal(HttpStatusCode.BadRequest, retiredProduct.StatusCode);

            using var foreignProduct = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/harborcu/accounts", harborTeller,
                OpeningRequest(available.ProductId, available.ProductVersion, eligibleHarborParty, today));
            Assert.Equal(HttpStatusCode.BadRequest, foreignProduct.StatusCode);

            using var futureProduct = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller,
                OpeningRequest(future.ProductId, future.ProductVersion, eligibleDemoParty, today));
            Assert.Equal(HttpStatusCode.BadRequest, futureProduct.StatusCode);

            using var missingDate = await identity.SendAsync(HttpMethod.Post,
                "/api/tenants/demobank/accounts", demoTeller,
                new { openingAmount = 14m, currency = "USD", partyId = eligibleDemoParty, productId = available.ProductId });
            Assert.Equal(HttpStatusCode.BadRequest, missingDate.StatusCode);
        });
    }

    private async Task<Guid> OpenAccountAsync(
        IdentityProbe identity, string token, ProductSelection product, DateOnly asOf, bool omitVersion = false)
    {
        var tenant = "demobank";
        var partyId = await EligiblePartyAsync(identity, tenant, token);
        var body = ProductProbe.AddSelection(PartyProbe.AddPartyId(
            new { openingAmount = 19m, currency = "USD" }, partyId), product, asOf);
        if (omitVersion) body.Remove("productVersion");
        using var response = await identity.SendAsync(HttpMethod.Post,
            $"/api/tenants/{tenant}/accounts", token, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var result = await response.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        return result!.RootElement.GetProperty("id").GetGuid();
    }

    private async Task<Guid> EligiblePartyAsync(IdentityProbe identity, string tenant, string token)
    {
        var partyId = Guid.NewGuid();
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync(tenant, token, partyId);
        await parties.WaitForAccountEligibilityAsync(tenant, partyId, eligible: true);
        return partyId;
    }

    private async Task<JsonDocument> ReadOpenedEventAsync(IdentityProbe identity, Guid accountId)
    {
        var eventJson = await identity.ScalarAsync("accounts-demobank",
            "select data::text from mt_events where stream_id = @id", accountId) as string;
        Assert.NotNull(eventJson);
        return JsonDocument.Parse(eventJson);
    }

    private static object OpeningRequest(Guid productId, int version, Guid partyId, DateOnly asOf) => new
    {
        openingAmount = 14m,
        currency = "USD",
        partyId,
        productId,
        productVersion = version,
        asOf = asOf.ToString("yyyy-MM-dd")
    };

    private static void AssertProductTerms(
        JsonElement eventData, Guid productId, int version, ProductTerms expected, DateOnly effectiveFrom)
    {
        Assert.Equal(productId, FindPropertyRecursive(eventData, "productId").GetGuid());
        Assert.Equal(version, FindPropertyRecursive(eventData, "productVersion").GetInt32());
        var terms = FindPropertyRecursive(eventData, "terms");
        Assert.Equal(effectiveFrom, DateOnly.Parse(ProductProbe.GetProperty(terms, "effectiveFrom").GetString()!));
        Assert.Equal(expected.Currency, ProductProbe.GetProperty(terms, "currency").GetString());
        Assert.Equal(expected.AnnualInterestRate, ProductProbe.GetProperty(terms, "annualInterestRate").GetDecimal());
        Assert.Equal(expected.DayCountConvention, ProductProbe.GetProperty(terms, "dayCountConvention").GetString());
        Assert.Equal(expected.RoundingPolicy, ProductProbe.GetProperty(terms, "roundingPolicy").GetString());
        var fees = ProductProbe.GetProperty(terms, "feeRules").EnumerateArray().ToArray();
        Assert.Equal(expected.FeeRules.Count, fees.Length);
        foreach (var expectedFee in expected.FeeRules)
        {
            var fee = Assert.Single(fees, row => ProductProbe.GetProperty(row, "code").GetString() == expectedFee.Code);
            Assert.Equal(expectedFee.Amount, ProductProbe.GetProperty(fee, "amount").GetDecimal());
        }
    }

    private static JsonElement FindPropertyRecursive(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    try { return FindPropertyRecursive(property.Value, name); }
                    catch (InvalidOperationException) { }
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                try { return FindPropertyRecursive(item, name); }
                catch (InvalidOperationException) { }
            }
        }
        throw new InvalidOperationException($"No {name} field found in AccountOpened event data.");
    }
}
