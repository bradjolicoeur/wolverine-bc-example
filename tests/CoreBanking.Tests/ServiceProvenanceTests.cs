using System.Text.Json.Nodes;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class ServiceProvenanceTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("demobank", "overridden-actor")]
    [InlineData("demobank", "empty-actor-subject")]
    [InlineData("demobank", "actor-tenant-mismatch")]
    [InlineData("demobank", "untrusted-publisher")]
    [InlineData("demobank", "untrusted-broker-principal")]
    [InlineData("demobank", "missing-native-user-id")]
    [InlineData("demobank", "forged-header-user-id")]
    [InlineData("demobank", "unauthorized-service-client")]
    [InlineData("demobank", "cross-bank-envelope")]
    [InlineData("harborcu", "overridden-actor")]
    [InlineData("harborcu", "empty-actor-subject")]
    [InlineData("harborcu", "actor-tenant-mismatch")]
    [InlineData("harborcu", "untrusted-publisher")]
    [InlineData("harborcu", "untrusted-broker-principal")]
    [InlineData("harborcu", "missing-native-user-id")]
    [InlineData("harborcu", "forged-header-user-id")]
    [InlineData("harborcu", "unauthorized-service-client")]
    [InlineData("harborcu", "cross-bank-envelope")]
    public async Task InvalidBrokerProvenanceIsQuarantinedWithoutStateOrOutboxWrites(string tenant, string mutation)
    {
        var probe = new IdentityProbe(fixture);
        await using var broker = new DurabilityProbe(fixture);
        await broker.StartCaptureAsync();
        var teller = await probe.TokenAsync(tenant, "teller");
        await probe.OpenAsync(tenant, teller);
        var captured = await broker.CaptureAsync();
        var headers = captured["properties"]!["headers"]!.AsObject();
        Assert.Equal("accounts-service", captured["properties"]!["user_id"]!.GetValue<string>());
        var connectionResource = "rabbitmq-accounts";
        string? userId = "accounts-service";
        Reidentify(captured);
        var other = tenant == "demobank" ? "harborcu" : "demobank";
        switch (mutation)
        {
            case "overridden-actor": headers["actor"] = "forged-actor"; break;
            case "empty-actor-subject": headers["actor_id"] = ""; break;
            case "actor-tenant-mismatch": headers["tenant_id"] = other; break;
            case "untrusted-publisher": headers["publisher"] = "Untrusted.Publisher"; break;
            case "untrusted-broker-principal":
                connectionResource = "rabbitmq";
                var adminConnection = new Uri(await fixture.GetConnectionStringAsync("rabbitmq")
                    ?? throw new InvalidOperationException("Missing broker management resource."));
                userId = Uri.UnescapeDataString(adminConnection.UserInfo.Split(':')[0]);
                break;
            case "missing-native-user-id": userId = null; break;
            case "forged-header-user-id":
                userId = null;
                headers["user_id"] = "accounts-service";
                headers["broker_user_id"] = "accounts-service";
                break;
            case "unauthorized-service-client":
                connectionResource = "rabbitmq-finance";
                userId = "finance-service";
                break;
            case "cross-bank-envelope":
                headers["tenant-id"] = other;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        await probe.AssertDeniedWithoutWritesAsync(async () =>
        {
            var messageId = await BrokerPublisher.PublishAsync(fixture, captured, connectionResource, userId);
            await probe.WaitForRejectedAsync(messageId);
        });
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task ValidAccountsServiceIdentityCanPublishWithinItsBankWithoutLeakingCredentials(string tenant)
    {
        var probe = new IdentityProbe(fixture);
        await using var broker = new DurabilityProbe(fixture);
        await broker.StartCaptureAsync();
        var teller = await probe.TokenAsync(tenant, "teller");
        await probe.OpenAsync(tenant, teller);
        var captured = await broker.CaptureAsync();
        var id = Reidentify(captured);
        Assert.Equal("accounts-service", captured["properties"]!["user_id"]!.GetValue<string>());
        Assert.False(captured["properties"]!["headers"]!.AsObject().ContainsKey("service_token"),
            "Durable envelopes must not contain service bearer tokens.");
        Assert.False(System.Text.RegularExpressions.Regex.IsMatch(captured.ToJsonString(),
            @"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+"),
            "A bearer credential was forwarded in a durable envelope.");
        var delivery = await broker.PublishAsync(captured);
        await broker.WaitForJournalAsync(tenant, id);
        await DurabilityProbe.UntilAsync(async () =>
            (long)(await probe.ScalarAsync($"finance-{tenant}",
                "select count(*) from wolverine_incoming_envelopes where id = @id and status = 'Handled'", delivery))! == 1,
            "Authorized service envelope durable acknowledgement");
        var other = tenant == "demobank" ? "harborcu" : "demobank";
        Assert.Equal(0L, (long)(await probe.ScalarAsync($"finance-{other}",
            "select count(*) from mt_events where stream_id = @id", id))!);
    }

    private static Guid Reidentify(JsonObject captured)
    {
        var payload = JsonNode.Parse(captured["payload"]!.GetValue<string>())!.AsObject();
        var key = payload.Single(item => item.Key.Equals("accountId", StringComparison.OrdinalIgnoreCase)).Key;
        var id = Guid.NewGuid();
        payload[key] = id;
        captured["payload"] = payload.ToJsonString();
        captured["properties"]!["headers"]!["source_event_id"] = id.ToString("D");
        return id;
    }

    [Fact]
    public async Task BrokerRejectsForgedNativeUserIdWithoutStateOrOutboxWrites()
    {
        var probe = new IdentityProbe(fixture);
        await probe.AssertDeniedWithoutWritesAsync(async () =>
            Assert.Equal((ushort)406, await BrokerPublisher.RejectImpersonationAsync(fixture)));
    }
}
