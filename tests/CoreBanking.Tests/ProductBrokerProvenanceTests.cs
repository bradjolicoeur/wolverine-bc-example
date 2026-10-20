using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class ProductBrokerProvenanceTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("untrusted-native-publisher")]
    [InlineData("forged-publisher-header")]
    [InlineData("envelope-tenant-mismatch")]
    [InlineData("body-tenant-mismatch")]
    [InlineData("issuer-mismatch")]
    [InlineData("actor-mismatch")]
    [InlineData("bearer-header")]
    public async Task InvalidProductVersionBrokerContextIsQuarantinedWithoutBusinessWrites(string mutation)
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        await using var products = new ProductProbe(fixture);
        await products.StartCaptureAsync();
        var valid = await products.CreatePublishedAsync("demobank", ops, ProductProbe.BusinessDate);
        var captured = await products.CaptureAsync();
        await products.WaitForProductEventHandledAsync(captured);

        var headers = captured["properties"]!["headers"]!.AsObject();
        var payload = JsonNode.Parse(captured["payload"]!.GetValue<string>())!.AsObject();
        var productIdProperty = FindProperty(payload, "productId");
        var targetProductId = Guid.NewGuid();
        payload[productIdProperty] = targetProductId;
        captured["payload"] = payload.ToJsonString();
        SetHeader(headers, "source_event_id", $"{targetProductId:D}/{valid.ProductVersion}");

        var resource = "rabbitmq-accounts";
        string? nativeUser = "accounts-service";
        switch (mutation)
        {
            case "untrusted-native-publisher":
                resource = "rabbitmq-party";
                nativeUser = "party-service";
                break;
            case "forged-publisher-header":
                SetHeader(headers, "publisher", "CoreBanking.Products.Service");
                break;
            case "envelope-tenant-mismatch":
                SetHeader(headers, "tenant_id", "harborcu");
                SetHeader(headers, "tenant-id", "harborcu");
                break;
            case "body-tenant-mismatch":
                payload[FindProperty(payload, "tenantId")] = "harborcu";
                captured["payload"] = payload.ToJsonString();
                break;
            case "issuer-mismatch":
                SetHeader(headers, "issuer", "http://localhost:18080/realms/harborcu");
                break;
            case "actor-mismatch":
                SetHeader(headers, "actor", "untrusted-product-actor");
                break;
            case "bearer-header":
                SetHeader(headers, "service_token", "not-a-real-token");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            var messageId = await BrokerPublisher.PublishAsync(fixture, captured, resource, nativeUser,
                routingKey: "accounts.product-catalog");
            await identity.WaitForRejectedAccountMessageAsync(messageId);
        });
        Assert.Equal(0L, await identity.ScalarAsync("accounts-demobank",
            "select count(*) from mt_events where stream_id = @id", targetProductId));
        Assert.Equal(0L, await identity.ScalarAsync("accounts-demobank",
            "select count(*) from mt_doc_availableproduct where id = @id", targetProductId));
    }


    [Fact]
    public async Task UntrustedPublisherCannotInjectProductRetirementIntoAccounts()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        await using var products = new ProductProbe(fixture);
        await products.StartCaptureAsync();
        var product = await products.CreatePublishedAsync("demobank", ops, ProductProbe.BusinessDate);
        var published = await products.CaptureAsync();
        await products.WaitForProductEventHandledAsync(published);
        await products.RetireAsync("demobank", ops, product.ProductId);
        var captured = await products.CaptureAsync();
        await products.WaitForProductEventHandledAsync(captured);

        var headers = captured["properties"]!["headers"]!.AsObject();
        var payload = JsonNode.Parse(captured["payload"]!.GetValue<string>())!.AsObject();
        var targetProductId = Guid.NewGuid();
        payload[FindProperty(payload, "productId")] = targetProductId;
        captured["payload"] = payload.ToJsonString();
        SetHeader(headers, "source_event_id", targetProductId.ToString("D"));

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            var messageId = await BrokerPublisher.PublishAsync(fixture, captured,
                connectionResource: "rabbitmq-accounts",
                userId: "accounts-service",
                routingKey: "accounts.product-catalog");
            await identity.WaitForRejectedAccountMessageAsync(messageId);
        });
        Assert.Equal(0L, await identity.ScalarAsync("accounts-demobank",
            "select count(*) from mt_doc_availableproduct where id = @id", targetProductId));
    }

    [Fact]
    public async Task BrokerCannotInjectLocalDraftProductCommandIntoProductsControlQueue()
    {
        var identity = new IdentityProbe(fixture);
        var ops = await identity.TokenAsync("demobank", "ops");
        await using var products = new ProductProbe(fixture);
        await products.StartCaptureAsync();
        _ = await products.CreatePublishedAsync("demobank", ops, ProductProbe.BusinessDate);
        var captured = await products.CaptureAsync();
        await products.WaitForProductEventHandledAsync(captured);
        var targetProductId = Guid.NewGuid();
        var forgedCommand = JsonSerializer.Serialize(new
        {
            productId = targetProductId,
            name = "forged broker-injected local product",
            idempotencyId = (string?)null
        });

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            var messageId = await BrokerPublisher.PublishAsync(fixture, captured,
                connectionResource: "rabbitmq-accounts",
                userId: "accounts-service",
                routingKey: "products",
                messageType: "CoreBanking.Products.Service.Features.DraftProduct",
                payload: forgedCommand);
            await products.WaitForRejectedCommandAsync(messageId);
        });

        Assert.Equal(0L, await identity.ScalarAsync("products-demobank",
            "select count(*) from mt_streams where id = @id", targetProductId));
        Assert.Equal(0L, await identity.ScalarAsync("products-demobank",
            "select count(*) from mt_events where stream_id = @id", targetProductId));
    }

    private static string FindProperty(JsonObject json, string name) =>
        json.Select(pair => pair.Key).Single(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static void SetHeader(JsonObject headers, string name, string value)
    {
        var existing = headers.Select(pair => pair.Key)
            .FirstOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));
        headers[existing ?? name] = value;
    }
}
