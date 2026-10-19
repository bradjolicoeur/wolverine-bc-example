using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.Testing;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class BrokerTenantIsolationTests(AspireFixture fixture)
{
    [Theory]
    [InlineData("header-body-mismatch")]
    [InlineData("unknown-envelope-tenant")]
    public async Task BrokerDeliveredInvalidTenantContextIsPoisonedWithoutBusinessWrites(string mutation)
    {
        using var management = fixture.Application.CreateHttpClient("rabbitmq", "management");
        var rabbitConnection = new Uri(await fixture.GetConnectionStringAsync("rabbitmq")
            ?? throw new InvalidOperationException("Missing Rabbit connection."));
        var credentials = Uri.UnescapeDataString(rabbitConnection.UserInfo);
        management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
        var queue = $"test-tenant-capture-{Guid.NewGuid():N}";
        var queueUrl = $"/api/queues/%2F/{queue}";
        using var declared = await management.PutAsJsonAsync(queueUrl,
            new { durable = true, auto_delete = false, arguments = new { } }, TestContext.Current.CancellationToken);
        declared.EnsureSuccessStatusCode();
        try
        {
            using var bound = await management.PostAsJsonAsync($"/api/bindings/%2F/e/accounts.events/q/{queue}",
                new { routing_key = "", arguments = new { } }, TestContext.Current.CancellationToken);
            bound.EnsureSuccessStatusCode();
            var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
            using var open = new HttpRequestMessage(HttpMethod.Post, "/api/accounts")
            {
                Content = JsonContent.Create(new { openingAmount = 17m, currency = "USD" })
            };
            open.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await fixture.Accounts.SendAsync(open, TestContext.Current.CancellationToken);
            Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
            using var opened = await response.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
            var originalAccount = opened!.RootElement.GetProperty("id").GetGuid();
            await WaitForOriginalJournalAsync(originalAccount);
            var captured = await CaptureAsync(management, queueUrl);
            var properties = captured["properties"]!.DeepClone().AsObject();
            var headers = properties["headers"]!.AsObject();
            var payload = JsonNode.Parse(captured["payload"]!.GetValue<string>())!.AsObject();
            var idProperty = payload.Single(property => property.Key.Equals("accountId", StringComparison.OrdinalIgnoreCase)).Key;
            payload[idProperty] = Guid.NewGuid();
            var messageId = Guid.NewGuid();
            properties["message_id"] = messageId.ToString();
            if (mutation == "header-body-mismatch")
                headers["tenant_id"] = "harborcu";
            else
                headers["tenant-id"] = "unknown-bank";
            var before = await EventCountsAsync();
            using var published = await management.PostAsJsonAsync("/api/exchanges/%2F/amq.default/publish",
                new { properties, routing_key = "finance.account-opened", payload = payload.ToJsonString(), payload_encoding = "string" },
                TestContext.Current.CancellationToken);
            published.EnsureSuccessStatusCode();
            using var publishResult = await published.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
            Assert.True(publishResult!.RootElement.GetProperty("routed").GetBoolean());
            await WaitForPoisonAsync(messageId);
            Assert.Equal(before, await EventCountsAsync());
        }
        finally
        {
            using var deleted = await management.DeleteAsync(queueUrl, CancellationToken.None);
            deleted.EnsureSuccessStatusCode();
        }
    }

    private static async Task<JsonObject> CaptureAsync(HttpClient management, string queueUrl)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        do
        {
            using var response = await management.PostAsJsonAsync($"{queueUrl}/get",
                new { count = 1, ackmode = "ack_requeue_false", encoding = "auto", truncate = 50000 },
                TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
            var items = await response.Content.ReadFromJsonAsync<JsonArray>(TestContext.Current.CancellationToken);
            if (items!.Count > 0)
                return items[0]!.AsObject();
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < deadline);
        throw new TimeoutException("Did not capture the typed AccountOpened integration envelope.");
    }

    private async Task WaitForOriginalJournalAsync(Guid id)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        do
        {
            using var response = await fixture.Finance.GetAsync($"/diagnostics/tenants/demobank/journals/{id}",
                TestContext.Current.CancellationToken);
            if (response.IsSuccessStatusCode)
                return;
            Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < deadline);
        throw new TimeoutException("Original Finance journal did not arrive.");
    }

    private async Task WaitForPoisonAsync(Guid messageId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        do
        {
            foreach (var resource in new[] { "finance-demobank", "finance-harborcu", "finance-master" })
            {
                await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                await using var command = new NpgsqlCommand(
                    "select to_jsonb(e)::text from wolverine_dead_letters e where id = @id", connection);
                command.Parameters.AddWithValue("id", messageId);
                var error = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
                if (error is not null)
                {
                    using var row = JsonDocument.Parse(error);
                    var exception = row.RootElement.GetProperty("exception_message").GetString();
                    Assert.NotNull(exception);
                    Assert.Contains("tenant", exception, StringComparison.OrdinalIgnoreCase);
                    return;
                }
            }
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < deadline);
        throw new TimeoutException($"Envelope {messageId} did not reach durable poison storage within 30 seconds.");
    }

    private async Task<long[]> EventCountsAsync()
    {
        var counts = new List<long>();
        foreach (var resource in new[] { "accounts-demobank", "accounts-harborcu", "finance-demobank", "finance-harborcu" })
        {
            await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand("select count(*) from mt_events", connection);
            counts.Add((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
        }
        return counts.ToArray();
    }
}
