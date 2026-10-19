using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class AuditPropagationTests(AspireFixture fixture)
{
    [Fact]
    public async Task AuthenticatedUsernameAndAllowlistedAuditReachFinanceWithoutPersistingBearerCredentials()
    {
        await using var probe = new DurabilityProbe(fixture);
        await probe.StartCaptureAsync();
        var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var opened = await probe.OpenAsync(token, Guid.NewGuid().ToString("N"), forgedAudit: true);
        Assert.Equal(HttpStatusCode.Created, opened.Status);
        Assert.NotNull(opened.Id);
        var captured = await probe.CaptureAsync();
        await probe.WaitForJournalAsync("demobank", opened.Id.Value);
        var messageId = Guid.Parse(captured["properties"]!["message_id"]!.GetValue<string>());
        await probe.WaitForHandledAsync(messageId);
        var accounts = await probe.ScalarAsync("accounts-demobank",
            "select to_jsonb(e)::text from mt_events e where stream_id = @id", opened.Id.Value) as string;
        var finance = await probe.ScalarAsync("finance-demobank",
            "select to_jsonb(e)::text from mt_events e where stream_id = @id", opened.Id.Value) as string;
        Assert.NotNull(accounts);
        Assert.NotNull(finance);
        using var accountRow = JsonDocument.Parse(accounts);
        using var financeRow = JsonDocument.Parse(finance);
        var account = accountRow.RootElement;
        var journal = financeRow.RootElement;
        var wireHeaders = captured["properties"]!["headers"]!.AsObject();
        Assert.Equal("teller1", account.GetProperty("user_name").GetString());
        Assert.Equal("teller1", journal.GetProperty("user_name").GetString());
        Assert.Equal("teller1", wireHeaders.Single(p =>
            p.Key.Replace("-", "", StringComparison.Ordinal).Equals("username", StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>());
        foreach (var (name, expected) in new[]
        {
            ("actor", "teller1"),
            ("issuer", "http://localhost:18080/realms/demobank"),
            ("tenant_id", "demobank"),
            ("publisher", "CoreBanking.Accounts.Api"),
            ("source_event_id", opened.Id.Value.ToString())
        })
        {
            Assert.Equal(expected, wireHeaders[name]!.GetValue<string>());
            Assert.Equal(expected, journal.GetProperty("headers").GetProperty(name).GetString());
        }
        var actorId = account.GetProperty("headers").GetProperty("actor_id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(actorId));
        Assert.Equal(actorId, wireHeaders["actor_id"]!.GetValue<string>());
        Assert.Equal(actorId, journal.GetProperty("headers").GetProperty("actor_id").GetString());
        var correlation = account.GetProperty("correlation_id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(correlation));
        Assert.Equal(correlation, journal.GetProperty("correlation_id").GetString());
        Assert.Equal(correlation, captured["properties"]!["correlation_id"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(account.GetProperty("causation_id").GetString()));
        Assert.Equal(messageId.ToString(), journal.GetProperty("causation_id").GetString());
        AssertSafe(captured.ToJsonString(), token);
        AssertSafe(accounts, token);
        AssertSafe(finance, token);

        foreach (var resource in new[]
        {
            "accounts-master", "accounts-demobank", "accounts-harborcu",
            "finance-master", "finance-demobank", "finance-harborcu"
        })
        foreach (var table in new[] { "wolverine_incoming_envelopes", "wolverine_outgoing_envelopes", "wolverine_dead_letters" })
        {
            var rows = await probe.ScalarAsync(resource,
                $"select coalesce(jsonb_agg(to_jsonb(e)), '[]'::jsonb)::text from {table} e") as string;
            Assert.NotNull(rows);
            AssertSafe(rows, token);
            using var stored = JsonDocument.Parse(rows);
            AssertBinaryColumnsSafe(stored.RootElement, token);
        }
    }

    private static void AssertBinaryColumnsSafe(JsonElement element, string token)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString()!;
            if (value.StartsWith("\\x", StringComparison.Ordinal))
                AssertSafe(Encoding.UTF8.GetString(Convert.FromHexString(value[2..])), token);
        }
        else if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject()) AssertBinaryColumnsSafe(property.Value, token);
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) AssertBinaryColumnsSafe(item, token);
    }

    private static void AssertSafe(string persisted, string token)
    {
        // Boolean assertions deliberately avoid printing the credential on a test failure.
        Assert.False(persisted.Contains(token, StringComparison.Ordinal), "Bearer credential leaked to persisted audit data.");
        foreach (var forbidden in new[] { "authorization", "bearer ", "access_token", "refresh_token", "untrusted-client-value", "must-not-be-persisted", "actor_role" })
            Assert.False(persisted.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                $"Disallowed audit data detected: {forbidden}.");
    }
}
