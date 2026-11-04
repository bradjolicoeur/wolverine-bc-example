using System.Text.Json;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Party.Contracts.V1;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.Contracts.Abstractions;
using Xunit;

namespace CoreBanking.Contracts.Tests;

public class ContractCompatibilityTests
{
    private static readonly JsonSerializerOptions JsonOptions = ContractSerialization.CreateJsonOptions();

    [Fact]
    public void AccountOpened_retains_its_existing_v1_wire_shape()
    {
        const string originalJson = """{"accountId":"5fbc9946-11c2-463c-800e-a8a9c98808a9","tenantId":"northbank","openingAmount":100.25,"currency":"USD","openedAt":"2026-01-02T03:04:05+00:00","contractVersion":1}""";

        var message = JsonSerializer.Deserialize<AccountOpened>(originalJson, JsonOptions);

        Assert.NotNull(message);
        Assert.Equal(Guid.Parse("5fbc9946-11c2-463c-800e-a8a9c98808a9"), message.AccountId);
        Assert.Equal("northbank", message.TenantId);
        Assert.Equal(100.25m, message.OpeningAmount);
        Assert.Equal("USD", message.Currency);
        Assert.Equal(1, message.ContractVersion);
        var serialized = JsonDocument.Parse(JsonSerializer.Serialize(message, JsonOptions));
        Assert.Equal(new[] { "accountId", "tenantId", "openingAmount", "currency", "openedAt", "contractVersion" },
            serialized.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
    }

    [Fact]
    public void V1_message_round_trips_with_tenant_correlation_and_business_identifiers()
    {
        var message = new PostAccountTransactionV1(
            "northbank",
            Guid.Parse("1df2c1cb-df00-4057-9ab4-39e3bf33c406"),
            Guid.Parse("3f345fb9-e46e-4ed6-a401-939255d89a82"),
            Guid.Parse("a0cd7b74-ae71-4e6a-bb53-37f714f8a08b"),
            3,
            Guid.Parse("39535024-aeef-477f-9c23-d93dad3e4cbc"),
            Guid.Parse("a5f86962-4290-4c42-9324-53f7634f830a"),
            "cash-deposit-2026-01-02",
            new DateOnly(2026, 1, 2),
            100.25m,
            "USD");

        var json = JsonSerializer.Serialize(message, JsonOptions);
        var copy = JsonSerializer.Deserialize<PostAccountTransactionV1>(json, JsonOptions);

        Assert.Equal(message, copy);
        using var document = JsonDocument.Parse(json);
        Assert.Equal("northbank", document.RootElement.GetProperty("tenantId").GetString());
        Assert.Equal(message.CorrelationId, document.RootElement.GetProperty("correlationId").GetGuid());
        Assert.Equal(message.AccountId, document.RootElement.GetProperty("accountId").GetGuid());
        Assert.Equal(message.ProductId, document.RootElement.GetProperty("productId").GetGuid());
        Assert.Equal("2026-01-02", document.RootElement.GetProperty("businessDate").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("contractVersion").GetInt32());
    }

    [Fact]
    public void V1_reader_ignores_additive_fields_from_a_newer_producer()
    {
        const string json = """{"tenantId":"northbank","correlationId":"1df2c1cb-df00-4057-9ab4-39e3bf33c406","partyId":"3f345fb9-e46e-4ed6-a401-939255d89a82","partyKind":"person","displayName":"Example Customer","contractVersion":1,"preferredLanguage":"en"}""";

        var message = JsonSerializer.Deserialize<StartOnboardingV1>(json, JsonOptions);

        Assert.NotNull(message);
        Assert.Equal("northbank", message.TenantId);
        Assert.Equal("person", message.PartyKind);
        Assert.Equal(1, message.ContractVersion);
    }

    [Theory]
    [MemberData(nameof(ContractCatalog.CompatibilityMessages), MemberType = typeof(ContractCatalog))]
    public void Every_contract_round_trips_and_accepts_additive_fields(string owner, string name)
    {
        var type = ContractCatalog.Find(owner, name);
        var constructor = Assert.Single(type.GetConstructors(), ctor => ctor.IsPublic);
        var message = constructor.Invoke(constructor.GetParameters().Select(parameter => Sample(parameter.ParameterType)).ToArray());
        var json = JsonSerializer.Serialize(message, type, JsonOptions);
        var copy = JsonSerializer.Deserialize(json, type, JsonOptions);
        Assert.Equivalent(message, copy, strict: true);

        var additiveJson = json[..^1] + ",\"futureOptionalField\":{\"enabled\":true}}";
        Assert.Equivalent(message, JsonSerializer.Deserialize(additiveJson, type, JsonOptions), strict: true);
        using var document = JsonDocument.Parse(json);
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("tenantId").GetString()));

        if (message is IIntegrationMessageV1 metadata)
        {
            Assert.NotEqual(Guid.Empty, metadata.CorrelationId);
            Assert.Equal(metadata.CorrelationId, document.RootElement.GetProperty("correlationId").GetGuid());
            Assert.Equal(1, metadata.ContractVersion);
            foreach (var field in new[] { "TenantId", "CorrelationId" })
                Assert.False(Assert.Single(constructor.GetParameters(), parameter => parameter.Name == field).IsOptional);
        }
        else
        {
            // Legacy DTOs retain envelope correlation rather than changing their wire bodies.
            Assert.Contains(name, new[] { "AccountOpened", "EndOfDayRunRequested" });
            var envelope = new Wolverine.Envelope(message) { CorrelationId = "existing-envelope-correlation" };
            Assert.Equal("existing-envelope-correlation", envelope.CorrelationId);
        }
    }

    [Fact]
    public void Party_decisions_publish_only_identifiers_outcome_time_and_reason_not_synthetic_identity_data()
    {
        var partyId = Guid.NewGuid();
        var correlation = Guid.NewGuid();
        var occurredAt = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        var eligible = new PartyEligibleV1("demobank", correlation, partyId, occurredAt);
        var ineligible = new PartyIneligibleV1("demobank", correlation, partyId, occurredAt, "SYNTHETIC_REJECTED");
        using var approval = JsonDocument.Parse(JsonSerializer.Serialize(eligible, JsonOptions));
        using var rejection = JsonDocument.Parse(JsonSerializer.Serialize(ineligible, JsonOptions));
        Assert.Equal(new[] { "tenantId", "correlationId", "partyId", "eligibleAt", "contractVersion" },
            approval.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(new[] { "tenantId", "correlationId", "partyId", "ineligibleAt", "reasonCode", "contractVersion" },
            rejection.RootElement.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public void Product_published_v1_preserves_original_payload_and_defaults_additive_terms()
    {
        const string original = """{"tenantId":"demobank","correlationId":"1df2c1cb-df00-4057-9ab4-39e3bf33c406","productId":"3f345fb9-e46e-4ed6-a401-939255d89a82","productVersion":1,"effectiveFrom":"2026-01-02","currency":"USD","annualInterestRate":0.025,"dayCountConvention":"Actual365","contractVersion":1}""";
        var legacy = JsonSerializer.Deserialize<ProductVersionPublishedV1>(original, JsonOptions)!;
        Assert.Empty(legacy.FeeRules);
        Assert.Equal("ToEven", legacy.RoundingPolicy);
        Assert.Equal(0.025m, legacy.AnnualInterestRate);
        Assert.Equal(new DateOnly(2026, 1, 2), legacy.EffectiveFrom);
        var complete = legacy with { FeeRules = [new("MONTHLY", 1.25m)], RoundingPolicy = "AwayFromZero" };
        Assert.Equivalent(complete, JsonSerializer.Deserialize<ProductVersionPublishedV1>(JsonSerializer.Serialize(complete, JsonOptions), JsonOptions), strict: true);
        Assert.Equal("CoreBanking.Contracts.V1.ProductVersionPublishedV1", new Wolverine.Envelope(complete).MessageType);
    }

    [Fact]
    public void Product_display_metadata_published_v1_has_a_unique_wire_identity_and_nullable_legacy_labels()
    {
        var message = new ProductDisplayMetadataPublishedV1(
            "demobank",
            Guid.Parse("1df2c1cb-df00-4057-9ab4-39e3bf33c406"),
            Guid.Parse("3f345fb9-e46e-4ed6-a401-939255d89a82"),
            2,
            "Legacy product",
            null,
            null,
            1);

        var json = JsonSerializer.Serialize(message, JsonOptions);
        var copy = JsonSerializer.Deserialize<ProductDisplayMetadataPublishedV1>(json, JsonOptions);

        Assert.Equal(message, copy);
        Assert.Equal("CoreBanking.Contracts.V1.ProductDisplayMetadataPublishedV1",
            new Wolverine.Envelope(message).MessageType);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(1, document.RootElement.GetProperty("contractVersion").GetInt32());
        Assert.Equal(1, document.RootElement.GetProperty("metadataRevision").GetInt32());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("productType").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("friendlyCode").ValueKind);
        Assert.Equal(new[]
        {
            "tenantId", "correlationId", "productId", "productVersion", "name", "productType", "friendlyCode",
            "metadataRevision", "contractVersion"
        }, document.RootElement.EnumerateObject().Select(property => property.Name));
    }

    private static object Sample(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(string) ? "northbank"
        : type == typeof(Guid) ? Guid.Parse("1df2c1cb-df00-4057-9ab4-39e3bf33c406")
        : type == typeof(DateOnly) ? new DateOnly(2026, 1, 2)
        : type == typeof(DateTimeOffset) ? DateTimeOffset.Parse("2026-01-02T03:04:05+00:00", System.Globalization.CultureInfo.InvariantCulture)
        : type == typeof(int) ? (object)1
        : type == typeof(long) ? (object)7L
        : type == typeof(decimal) ? 100.25m
        : throw new InvalidOperationException($"Provide compatibility test data for {type}.");
    }
}
