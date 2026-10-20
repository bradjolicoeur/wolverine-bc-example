using System.Text.Json.Nodes;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PartyBrokerProvenanceTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("accounts.party-eligibility", "wrong-native-publisher")]
    [InlineData("accounts.party-eligibility", "forged-service-header")]
    [InlineData("accounts.party-eligibility", "envelope-tenant-mismatch")]
    [InlineData("accounts.party-eligibility", "body-tenant-mismatch")]
    [InlineData("accounts.party-eligibility", "unknown-tenant")]
    [InlineData("accounts.party-eligibility", "issuer-mismatch")]
    [InlineData("accounts.party-eligibility", "bearer-header")]
    [InlineData("accounts.party-eligibility", "actor-mismatch")]
    [InlineData("accounts", "forged-service-header")]
    public async Task InvalidPartyEligibilityBrokerContextIsQuarantinedWithoutBusinessWrites(
        string targetQueue, string mutation)
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        await using var parties = new PartyProbe(fixture);
        await parties.StartCaptureAsync();
        var sourcePartyId = Guid.NewGuid();
        await parties.RegisterAsync("demobank", token, sourcePartyId);
        using (var status = await parties.WaitForStatusAsync("demobank", sourcePartyId, token,
                   value => value.GetProperty("state").GetString() == "Eligible"))
            Assert.Equal(sourcePartyId, status.RootElement.GetProperty("partyId").GetGuid());
        await parties.WaitForAccountEligibilityAsync("demobank", sourcePartyId, eligible: true);
        var captured = await parties.CaptureAsync();
        var headers = captured["properties"]!["headers"]!.AsObject();
        var payload = JsonNode.Parse(captured["payload"]!.GetValue<string>())!.AsObject();
        var partyIdProperty = payload.Single(pair => pair.Key.Equals("partyId", StringComparison.OrdinalIgnoreCase)).Key;
        var targetPartyId = Guid.NewGuid();
        payload[partyIdProperty] = targetPartyId;
        captured["payload"] = payload.ToJsonString();
        headers["source_event_id"] = targetPartyId.ToString("D");

        var connectionResource = "rabbitmq-party";
        string? nativeUserId = "party-service";
        var routedQueue = targetQueue;
        switch (mutation)
        {
            case "wrong-native-publisher":
                connectionResource = "rabbitmq-accounts";
                nativeUserId = "accounts-service";
                break;
            case "forged-service-header":
                headers["authenticated_service_id"] = "party-service";
                if (targetQueue == "accounts.party-eligibility")
                {
                    connectionResource = "rabbitmq-accounts";
                    nativeUserId = "accounts-service";
                }
                break;
            case "envelope-tenant-mismatch":
                headers["tenant-id"] = "harborcu";
                break;
            case "body-tenant-mismatch":
                var tenantProperty = payload.Single(pair => pair.Key.Equals("tenantId", StringComparison.OrdinalIgnoreCase)).Key;
                payload[tenantProperty] = "harborcu";
                captured["payload"] = payload.ToJsonString();
                break;
            case "unknown-tenant":
                var unknownTenantProperty = payload.Single(pair => pair.Key.Equals("tenantId", StringComparison.OrdinalIgnoreCase)).Key;
                payload[unknownTenantProperty] = "unknown-bank";
                headers["tenant_id"] = "unknown-bank";
                headers["tenant-id"] = "unknown-bank";
                captured["payload"] = payload.ToJsonString();
                break;
            case "issuer-mismatch":
                headers["issuer"] = "http://localhost:18080/realms/harborcu";
                break;
            case "bearer-header":
                headers["service_token"] = "not-a-real-token";
                break;
            case "actor-mismatch":
                headers["actor"] = "untrusted-actor";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            var messageId = await BrokerPublisher.PublishAsync(
                fixture, captured, connectionResource, nativeUserId, routedQueue);
            await identity.WaitForRejectedAccountMessageAsync(messageId);
        });
        Assert.Equal(0L, await identity.ScalarAsync("accounts-demobank",
            "select count(*) from mt_doc_eligibleparty where id = @id", targetPartyId));
        Assert.Equal(0L, await identity.ScalarAsync("accounts-demobank",
            "select count(*) from mt_events where stream_id = @id", targetPartyId));
        Assert.Equal(0L, await identity.ScalarAsync("finance-demobank",
            "select count(*) from mt_events where stream_id = @id", targetPartyId));
    }

    [Fact]
    public async Task BrokerCannotInjectLocalRegisterPartyCommandIntoPartyControlQueue()
    {
        var identity = new IdentityProbe(fixture);
        var token = await identity.TokenAsync("demobank", "teller");
        await using var parties = new PartyProbe(fixture);
        await parties.StartCaptureAsync();
        var seedPartyId = Guid.NewGuid();
        await parties.RegisterAsync("demobank", token, seedPartyId);
        using (var status = await parties.WaitForStatusAsync("demobank", seedPartyId, token,
                   value => value.GetProperty("state").GetString() == "Eligible"))
            Assert.Equal(seedPartyId, status.RootElement.GetProperty("partyId").GetGuid());
        var captured = await parties.CaptureAsync();
        var targetPartyId = Guid.NewGuid();
        var forgedCommand = System.Text.Json.JsonSerializer.Serialize(new
        {
            partyId = targetPartyId,
            syntheticName = "SYNTHETIC APPROVE broker-injection",
            syntheticDocument = $"DEMO-APPROVE-{targetPartyId:N}",
            idempotencyId = (string?)null,
            requestDigest = (string?)null
        });

        await identity.AssertDeniedWithoutWritesAsync(async () =>
        {
            var messageId = await BrokerPublisher.PublishAsync(
                fixture, captured,
                connectionResource: "rabbitmq-accounts",
                userId: "accounts-service",
                routingKey: "party",
                messageType: "CoreBanking.Party.Api.Features.RegisterParty",
                payload: forgedCommand);
            await identity.WaitForRejectedPartyCommandAsync(messageId);
        });

        Assert.Equal(0L, await identity.ScalarAsync("party-demobank",
            "select count(*) from mt_streams where id = @id", targetPartyId));
        Assert.Equal(0L, await identity.ScalarAsync("party-demobank",
            "select count(*) from mt_events where stream_id = @id", targetPartyId));
    }
}
