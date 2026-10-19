using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class BrokerDurabilityTests(AspireFixture fixture)
{
    [Fact]
    public async Task DuplicateSourceEventWithDifferentEnvelopeIdsPostsExactlyOneFinanceJournal()
    {
        await using var probe = new DurabilityProbe(fixture);
        await probe.StartCaptureAsync();
        var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var opened = await probe.OpenAsync(token, null);
        Assert.Equal(HttpStatusCode.Created, opened.Status);
        Assert.NotNull(opened.Id);
        var captured = await probe.CaptureAsync();
        Assert.Equal(opened.Id.Value.ToString(), captured["properties"]!["headers"]!["source_event_id"]!.GetValue<string>());
        await probe.WaitForJournalAsync("demobank", opened.Id.Value);
        var original = await probe.ScalarAsync("finance-demobank",
            "select jsonb_agg(to_jsonb(e) order by seq_id)::text from mt_events e where stream_id = @id", opened.Id.Value);
        var firstId = await probe.PublishAsync(captured);
        var secondId = await probe.PublishAsync(captured);
        Assert.NotEqual(firstId, secondId);
        await probe.WaitForHandledAsync(firstId);
        await probe.WaitForHandledAsync(secondId);
        Assert.Equal(original, await probe.ScalarAsync("finance-demobank",
            "select jsonb_agg(to_jsonb(e) order by seq_id)::text from mt_events e where stream_id = @id", opened.Id.Value));
        Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_events", opened.Id.Value));
        Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_streams", opened.Id.Value));
    }

    [Fact]
    public async Task TransientStorageFailuresRetryTheBrokerEnvelopeThenCommitOneJournal()
    {
        await using var probe = new DurabilityProbe(fixture);
        await probe.StartCaptureAsync();
        var (captured, accountId) = await NewUnprocessedEnvelopeAsync(probe);
        await using var failure = new FinanceStorageFailure(fixture, accountId, failures: 2);
        await failure.InstallAsync();
        var messageId = await probe.PublishAsync(captured);
        try
        {
            await probe.WaitForHandledAsync(messageId);
        }
        catch (TimeoutException exception)
        {
            var attempts = await failure.AttemptsAsync();
            var delivery = await probe.DescribeDeliveryAsync(messageId);
            throw new TimeoutException(
                $"{exception.Message} Stream insertion attempts: {attempts}.{Environment.NewLine}{delivery}", exception);
        }
        await probe.WaitForJournalAsync("demobank", accountId);
        Assert.Equal(3, await failure.AttemptsAsync());
        Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_events", accountId));
        foreach (var resource in new[] { "finance-demobank", "finance-master" })
            Assert.Equal(0L, await probe.ScalarAsync(resource,
                "select count(*) from wolverine_dead_letters where id = @id", messageId));
    }

    [Fact]
    public async Task ExhaustedBrokerEnvelopeReplaysFromWolverineErrorQueueExactlyOnceAfterRepair()
    {
        await using var probe = new DurabilityProbe(fixture);
        await probe.StartCaptureAsync();
        var (captured, accountId) = await NewUnprocessedEnvelopeAsync(probe);
        await using var failure = new FinanceStorageFailure(fixture, accountId, failures: int.MaxValue);
        await failure.InstallAsync();
        var messageId = await probe.PublishAsync(captured);
        var errorDatabase = await probe.WaitForDeadLetterAsync(messageId);
        var attempts = await failure.AttemptsAsync();
        Assert.InRange(attempts, 2L, 10L);
        Assert.Equal(0, await probe.CountAsync("finance-demobank", "mt_events", accountId));
        Assert.Equal(0, await probe.CountAsync("finance-demobank", "mt_streams", accountId));
        await failure.RepairAsync();
        Assert.Equal(messageId, await probe.ScalarAsync(errorDatabase,
            "update wolverine_dead_letters set replayable = true where id = @id returning id", messageId));
        await probe.WaitForHandledAsync(messageId);
        await probe.WaitForJournalAsync("demobank", accountId);
        Assert.Equal(0L, await probe.ScalarAsync(errorDatabase,
            "select count(*) from wolverine_dead_letters where id = @id", messageId));
        var duplicateId = await probe.PublishAsync(captured);
        await probe.WaitForHandledAsync(duplicateId);
        Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_events", accountId));
        Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_streams", accountId));
    }

    private async Task<(JsonObject Captured, Guid AccountId)> NewUnprocessedEnvelopeAsync(DurabilityProbe probe)
    {
        var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var opened = await probe.OpenAsync(token, null);
        Assert.Equal(HttpStatusCode.Created, opened.Status);
        Assert.NotNull(opened.Id);
        var captured = await probe.CaptureAsync();
        Assert.Equal(opened.Id.Value.ToString(), captured["properties"]!["headers"]!["source_event_id"]!.GetValue<string>());
        await probe.WaitForJournalAsync("demobank", opened.Id.Value);
        var payload = JsonNode.Parse(captured["payload"]!.GetValue<string>())!.AsObject();
        var id = Guid.NewGuid();
        var accountProperty = payload.Single(p => p.Key.Equals("accountId", StringComparison.OrdinalIgnoreCase)).Key;
        payload[accountProperty] = id;
        foreach (var property in payload.Select(p => p.Key).Where(key =>
                     key.Equals("sourceEventId", StringComparison.OrdinalIgnoreCase) || key.Equals("eventId", StringComparison.OrdinalIgnoreCase)).ToArray())
            payload[property] = Guid.NewGuid();
        captured["payload"] = payload.ToJsonString();
        captured["properties"]!["headers"]!["source_event_id"] = id.ToString();
        return (captured, id);
    }
}
