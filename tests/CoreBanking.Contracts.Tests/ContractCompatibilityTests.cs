using System.Reflection;
using System.Text.Json;
using CoreBanking.Contracts;
using CoreBanking.Contracts.V1;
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

    [Fact]
    public void Versioned_messages_require_tenant_and_correlation_in_their_contract_shape()
    {
        var messageTypes = typeof(IntegrationMessageV1).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsSealed: true }
                           && typeof(IntegrationMessageV1).IsAssignableFrom(type));

        Assert.NotEmpty(messageTypes);
        foreach (var messageType in messageTypes)
        {
            Assert.NotNull(messageType.GetProperty(nameof(IntegrationMessageV1.TenantId)));
            Assert.NotNull(messageType.GetProperty(nameof(IntegrationMessageV1.CorrelationId)));
            Assert.NotNull(messageType.GetProperty(nameof(IntegrationMessageV1.ContractVersion)));
            Assert.StartsWith("CoreBanking.Contracts.V1.", messageType.FullName);
        }
    }

    [Fact]
    public void Contracts_assembly_does_not_reference_persistence_or_domain_assemblies()
    {
        var references = typeof(AccountOpened).Assembly.GetReferencedAssemblies().Select(reference => reference.Name!).ToArray();

        Assert.DoesNotContain(references, name => name.Equals("Marten", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(references, name => name.StartsWith("CoreBanking.", StringComparison.Ordinal)
                                                   && (name.Contains("Domain", StringComparison.OrdinalIgnoreCase)
                                                       || name.Contains("Persistence", StringComparison.OrdinalIgnoreCase)));
    }
}
