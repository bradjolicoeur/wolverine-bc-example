using System.Security.Claims;
using System.Text.Json;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using PartyFeatures = CoreBanking.Party.Api.Features;
using ProductFeatures = CoreBanking.Products.Service.Features;
using AccountFeatures = CoreBanking.Accounts.Api.Features;
using FinanceFeatures = CoreBanking.Finance.Service.Features;
using AccrualFeatures = CoreBanking.Accruals.Service.Features;
using ProductDomain = CoreBanking.Products.Service.Domain;
using FinanceDomain = CoreBanking.Finance.Service;

namespace CoreBanking.Tests;

public sealed class ContractScaffoldingTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly BankTenantRegistry Tenants = new(BankTenantRegistry.DevelopmentBanks);

    [Fact]
    public void Read_contracts_preserve_paging_enum_and_nullable_metadata_shapes()
    {
        Assert.True(new PartyFeatures.PartyDirectoryQuery("ja", Page: 1, PageSize: 100).IsValid());
        Assert.False(new PartyFeatures.PartyDirectoryQuery("j").IsValid());
        Assert.False(new PartyFeatures.PartyDirectoryQuery(" jam ").IsValid());
        Assert.False(new PartyFeatures.PartyDirectoryQuery("jam", PageSize: 101).IsValid());
        Assert.False(new PartyFeatures.PartyDirectoryQuery("jam", (PartyFeatures.PartyDirectoryEligibility)99).IsValid());
        Assert.True(new ProductFeatures.ProductCatalogQuery(ProductFeatures.ProductCatalogStatus.Retired, "save", 1, 100).IsValid());
        Assert.False(new ProductFeatures.ProductCatalogQuery(Query: " ").IsValid());
        Assert.False(new AccountFeatures.AccountDirectoryQuery(Page: 0).IsValid());
        Assert.False(new FinanceFeatures.StatementCollectionQuery(PageSize: 0).IsValid());
        Assert.True(new FinanceFeatures.PeriodReadinessQuery(
            new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)).IsValid());
        Assert.False(new FinanceFeatures.PeriodReadinessQuery(
            new DateOnly(2026, 11, 1), new DateOnly(2026, 10, 31)).IsValid());
        Assert.False(new ProductFeatures.ProductCatalogQuery((ProductFeatures.ProductCatalogStatus)99).IsValid());

        var party = new PartyFeatures.PartyDirectoryItem(
            Guid.Parse("50a2b3c4-d5e6-4789-8a01-1234567890ab"), "SYNTHETIC Jamie Doe", null, null, null,
            "Pending", 1, null);
        var partyPage = new PartyFeatures.PartyDirectoryPage<PartyFeatures.PartyDirectoryItem>(
            [party], 1, 20, 1, false, new PartyFeatures.PartyDirectoryFreshness(DateTimeOffset.UnixEpoch));
        using var partyJson = JsonDocument.Parse(JsonSerializer.Serialize(partyPage, JsonOptions));
        Assert.Equal(1, partyJson.RootElement.GetProperty("page").GetInt32());
        Assert.Equal(20, partyJson.RootElement.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, partyJson.RootElement.GetProperty("totalItems").GetInt32());
        Assert.False(partyJson.RootElement.GetProperty("hasNextPage").GetBoolean());
        var emptyPage = new PartyFeatures.PartyDirectoryPage<PartyFeatures.PartyDirectoryItem>(
            [], 1, 20, 0, false, new PartyFeatures.PartyDirectoryFreshness(DateTimeOffset.UnixEpoch));
        using var emptyJson = JsonDocument.Parse(JsonSerializer.Serialize(emptyPage, JsonOptions));
        Assert.Empty(emptyJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(0, emptyJson.RootElement.GetProperty("totalItems").GetInt32());
        Assert.Equal("transactional", partyJson.RootElement.GetProperty("freshness").GetProperty("kind").GetString());
        var partyItem = partyJson.RootElement.GetProperty("items")[0];
        Assert.True(partyItem.GetProperty("syntheticDocumentReference").ValueKind == JsonValueKind.Null);
        Assert.True(partyItem.GetProperty("locality").ValueKind == JsonValueKind.Null);
        Assert.True(partyItem.GetProperty("eligibilityDecisionAt").ValueKind == JsonValueKind.Null);
        var summary = new PartyFeatures.PartySummaryResponse(
            party.PartyId, party.DisplayName, party.SyntheticDocumentReference, party.Locality,
            party.MaskedReference, party.Eligibility, party.DirectoryRevision, party.EligibilityDecisionAt,
            new PartyFeatures.PartyDirectoryFreshness(DateTimeOffset.UnixEpoch));
        using var summaryJson = JsonDocument.Parse(JsonSerializer.Serialize(summary, JsonOptions));
        Assert.Equal(party.PartyId, summaryJson.RootElement.GetProperty("partyId").GetGuid());
        Assert.False(summaryJson.RootElement.TryGetProperty("party", out _));
        Assert.Equal("transactional", summaryJson.RootElement.GetProperty("freshness").GetProperty("kind").GetString());

        var legacyProduct = new ProductFeatures.ProductCatalogItem(
            Guid.NewGuid(), "Legacy", null, null, false, "Published", [], 1, false);
        var productJson = JsonSerializer.Serialize(legacyProduct, JsonOptions);
        Assert.Contains("\"productType\":null", productJson, StringComparison.Ordinal);
        Assert.Contains("\"friendlyCode\":null", productJson, StringComparison.Ordinal);
        Assert.Equal(4, Enum.GetValues<PartyFeatures.PartyDirectoryEligibility>().Length);
        Assert.Equal(4, Enum.GetValues<ProductFeatures.ProductCatalogStatus>().Length);
    }

    [Fact]
    public void Directory_and_period_contracts_keep_missing_or_not_yet_observed_values_explicit()
    {
        var pendingLabel = AccountFeatures.ProductVersionDisplayLabel.Pending;
        Assert.Null(pendingLabel.Name);
        Assert.Null(pendingLabel.ProductType);
        Assert.Null(pendingLabel.FriendlyCode);
        Assert.Null(pendingLabel.MetadataRevision);
        Assert.Equal("Pending", pendingLabel.LabelStatus);

        var account = new AccountFeatures.AccountDirectoryItem(
            Guid.NewGuid(), null, null, "Pending", "Open", "USD", Guid.NewGuid(), 1, pendingLabel);
        var accountJson = JsonSerializer.Serialize(account, JsonOptions);
        Assert.Contains("\"partyId\":null", accountJson, StringComparison.Ordinal);
        Assert.Contains("\"accountReference\":null", accountJson, StringComparison.Ordinal);
        var incompleteLegacy = new AccountFeatures.AccountDirectoryItem(
            Guid.NewGuid(), null, null, "Pending", "Open", "USD", null, null, pendingLabel);
        var incompleteJson = JsonSerializer.Serialize(incompleteLegacy, JsonOptions);
        Assert.Contains("\"productId\":null", incompleteJson, StringComparison.Ordinal);
        Assert.Contains("\"productVersion\":null", incompleteJson, StringComparison.Ordinal);
        Assert.DoesNotContain("balance", accountJson, StringComparison.OrdinalIgnoreCase);

        var statement = new FinanceFeatures.StatementCollectionItem(
            Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31),
            1, 0, null);
        var statementJson = JsonSerializer.Serialize(statement, JsonOptions);
        Assert.Contains("\"lastStatementProjectedAt\":null", statementJson, StringComparison.Ordinal);
        Assert.DoesNotContain("openingBalance", statementJson, StringComparison.Ordinal);
        Assert.DoesNotContain("closingBalance", statementJson, StringComparison.Ordinal);

        var readiness = new FinanceFeatures.PeriodReadinessResponse(
            Guid.NewGuid(), new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), [], [], null, null, false,
            DateTimeOffset.UnixEpoch);
        var readinessJson = JsonSerializer.Serialize(readiness, JsonOptions);
        Assert.Contains("\"trialBalanceFresh\":null", readinessJson, StringComparison.Ordinal);
        Assert.Contains("\"trialBalanceBalanced\":null", readinessJson, StringComparison.Ordinal);

        var sourceId = Guid.NewGuid();
        Assert.True(new AccrualFeatures.AccrualInputEvidenceQuery(new DateOnly(2026, 10, 31), [sourceId]).IsValid());
        Assert.False(new AccrualFeatures.AccrualInputEvidenceQuery(new DateOnly(2026, 10, 31), [sourceId, sourceId]).IsValid());
        Assert.False(new AccrualFeatures.AccrualInputEvidenceQuery(default, []).IsValid());
        Assert.False(new AccrualFeatures.AccrualInputEvidenceQuery(
            new DateOnly(2026, 10, 31), [Guid.Empty]).IsValid());
        var oneHundredIds = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray();
        Assert.True(new AccrualFeatures.AccrualInputEvidenceQuery(
            new DateOnly(2026, 10, 31), oneHundredIds).IsValid());
        Assert.False(new AccrualFeatures.AccrualInputEvidenceQuery(
            new DateOnly(2026, 10, 31), [.. oneHundredIds, Guid.NewGuid()]).IsValid());
        var evidence = new AccrualFeatures.AccrualInputEvidenceResponse(
            Guid.NewGuid(), false, null, null, null, null, [], [sourceId], DateTimeOffset.UnixEpoch);
        var evidenceJson = JsonSerializer.Serialize(evidence, JsonOptions);
        Assert.Contains("\"openingObserved\":false", evidenceJson, StringComparison.Ordinal);
        Assert.Contains("\"openingBusinessDate\":null", evidenceJson, StringComparison.Ordinal);
        Assert.Contains("\"productVersion\":null", evidenceJson, StringComparison.Ordinal);
        Assert.Contains("\"openingBalance\":null", evidenceJson, StringComparison.Ordinal);
        Assert.Contains("\"terms\":null", evidenceJson, StringComparison.Ordinal);
        Assert.Equal(100, AccrualFeatures.AccrualInputEvidenceQuery.MaximumSourceEventIds);
    }

    [Fact]
    public void Pre_change_stored_event_payloads_still_deserialize_without_changing_their_identities()
    {
        var drafted = JsonSerializer.Deserialize<ProductDomain.ProductDrafted>(Fixture("product-drafted.json"));
        Assert.Equal("Everyday Checking", drafted?.Name);
        Assert.Equal("ProductDrafted", typeof(ProductDomain.ProductDrafted).Name);
        Assert.Equal("CoreBanking.Products.Service.Domain.ProductDrafted", typeof(ProductDomain.ProductDrafted).FullName);
        Assert.Equal(new[] { "Name" }, typeof(ProductDomain.ProductDrafted).GetConstructors().Single()
            .GetParameters().Select(parameter => parameter.Name));
        using var draftedJson = JsonDocument.Parse(Fixture("product-drafted.json"));
        Assert.Equal(new[] { "Name" }, draftedJson.RootElement.EnumerateObject().Select(property => property.Name));

        var localAccountJson = Fixture("account-opened-local-event.json");
        var localAccountOpened = JsonSerializer.Deserialize<CoreBanking.Accounts.Api.AccountOpened>(localAccountJson);
        Assert.NotNull(localAccountOpened);
        Assert.Equal(500m, localAccountOpened.OpeningAmount);
        Assert.Equal(new DateOnly(2026, 10, 1), localAccountOpened.BusinessDate);
        Assert.Equal("USD", localAccountOpened.Terms?.Currency);
        Assert.Equal("CoreBanking.Accounts.Api.AccountOpened", typeof(CoreBanking.Accounts.Api.AccountOpened).FullName);
        Assert.Equal(new[] { "OpeningAmount", "Currency", "OpenedAt", "PartyId", "Terms", "BusinessDate" },
            typeof(CoreBanking.Accounts.Api.AccountOpened).GetConstructors().Single().GetParameters()
                .Select(parameter => char.ToUpperInvariant(parameter.Name![0]) + parameter.Name[1..]));
        using var localAccountJsonDocument = JsonDocument.Parse(localAccountJson);
        Assert.Equal(new[] { "OpeningAmount", "Currency", "OpenedAt", "PartyId", "Terms", "BusinessDate" },
            localAccountJsonDocument.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.NotEqual(typeof(CoreBanking.Accounts.Contracts.AccountOpened), typeof(CoreBanking.Accounts.Api.AccountOpened));
        Assert.NotEqual(typeof(CoreBanking.Accounts.Contracts.AccountOpened).Assembly,
            typeof(CoreBanking.Accounts.Api.AccountOpened).Assembly);

        var revisionJson = Fixture("statement-revision-issued.json");
        var revision = JsonSerializer.Deserialize<FinanceDomain.StatementRevisionIssuedEvent>(revisionJson);
        Assert.NotNull(revision);
        Assert.Equal("CoreBanking.Finance.Service.StatementRevisionIssuedEvent",
            typeof(FinanceDomain.StatementRevisionIssuedEvent).FullName);
        Assert.Equal(1, revision.Revision);
        Assert.Single(revision.Lines);
        Assert.Equal(-500m, revision.Lines[0].Amount);
        using var stored = JsonDocument.Parse(revisionJson);
        Assert.False(stored.RootElement.TryGetProperty("Balances", out _));
        Assert.False(stored.RootElement.TryGetProperty("balances", out _));
        Assert.Null(revision.Balances);
        Assert.Equal("Unavailable", revision.BalanceStatus);
        Assert.Equal(new[]
        {
            "TenantId", "StatementId", "AccountId", "ProductId", "ProductVersion", "Currency", "PeriodStart",
            "PeriodEnd", "Revision", "ReplacesRevision", "CorrectionReason", "IssuedAt", "EventWatermark",
            "ProjectionWatermark", "Lines"
        }, typeof(FinanceDomain.StatementRevisionIssuedEvent).GetConstructors().Single()
            .GetParameters().Select(parameter => parameter.Name).Select(name => char.ToUpperInvariant(name![0]) + name[1..]));
    }

    [Theory]
    [InlineData("teller")]
    [InlineData("customer-service")]
    [InlineData("ops")]
    [InlineData("auditor")]
    public async Task Staff_directory_policies_allow_only_the_existing_staff_role_set_on_the_same_bank(string role)
    {
        using var provider = AuthorizationProvider();
        var bank = Tenants.All[0];
        var allowed = await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(
            BankPrincipal(bank, role), BankContext(bank.TenantId), BankAuthentication.Policies.StaffDirectoryRead);
        var accountAllowed = await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(
            BankPrincipal(bank, role), BankContext(bank.TenantId), BankAuthentication.Policies.AccountDirectoryRead);
        Assert.True(allowed.Succeeded);
        Assert.True(accountAllowed.Succeeded);
    }

    [Theory]
    [InlineData("ops", true)]
    [InlineData("auditor", true)]
    [InlineData("teller", false)]
    [InlineData("customer-service", false)]
    [InlineData("customer", false)]
    [InlineData("unknown-role", false)]
    public async Task Finance_read_policy_is_ops_or_auditor_only(string role, bool expected)
    {
        using var provider = AuthorizationProvider();
        var bank = Tenants.All[0];
        var result = await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(
            BankPrincipal(bank, role), BankContext(bank.TenantId), BankAuthentication.Policies.FinanceRead);
        Assert.Equal(expected, result.Succeeded);
    }

    [Fact]
    public async Task New_and_existing_service_policies_retain_bank_route_and_customer_boundaries()
    {
        using var provider = AuthorizationProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var bank = Tenants.All[0];
        Assert.False((await authorization.AuthorizeAsync(
            BankPrincipal(bank, "teller", issuer: "http://attacker.invalid/realms/demobank"),
            BankContext(bank.TenantId), BankAuthentication.Policies.StaffDirectoryRead)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(
            BankPrincipal(bank, "teller", tenant: BankTenantRegistry.HarborCreditUnion),
            BankContext(bank.TenantId), BankAuthentication.Policies.StaffDirectoryRead)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(
            BankPrincipal(bank, "teller", canonicalTenant: BankTenantRegistry.HarborCreditUnion),
            BankContext(bank.TenantId), BankAuthentication.Policies.StaffDirectoryRead)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(
            BankPrincipal(bank, "teller"), BankContext(BankTenantRegistry.HarborCreditUnion),
            BankAuthentication.Policies.AccountDirectoryRead)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(
            BankPrincipal(bank, "customer"), BankContext(bank.TenantId), BankAuthentication.Policies.AccountRead)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(
            BankPrincipal(bank, "customer"), BankContext(bank.TenantId), BankAuthentication.Policies.StaffDirectoryRead)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(
            BankPrincipal(bank, "unknown-role"), BankContext(bank.TenantId), BankAuthentication.Policies.StaffDirectoryRead)).Succeeded);
    }

    private static ServiceProvider AuthorizationProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options => BankAuthentication.ConfigureAuthorizationPolicies(options, Tenants));
        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal BankPrincipal(
        BankTenant bank,
        string role,
        string? issuer = null,
        string? tenant = null,
        string? canonicalTenant = null)
    {
        var identity = new ClaimsIdentity("test", "preferred_username", "roles");
        identity.AddClaim(new Claim("sub", "test-subject"));
        identity.AddClaim(new Claim("preferred_username", "test-user"));
        identity.AddClaim(new Claim("iss", issuer ?? bank.Issuer));
        identity.AddClaim(new Claim("tenant_id", tenant ?? bank.TenantId));
        identity.AddClaim(new Claim(BankTenantRegistry.CanonicalTenantClaim, canonicalTenant ?? bank.TenantId));
        identity.AddClaim(new Claim("roles", role));
        return new ClaimsPrincipal(identity);
    }

    private static DefaultHttpContext BankContext(string tenant)
    {
        var context = new DefaultHttpContext();
        context.Request.RouteValues["tenantId"] = tenant;
        return context;
    }

    private static string Fixture(string fileName) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CompatibilityFixtures", fileName));
}
