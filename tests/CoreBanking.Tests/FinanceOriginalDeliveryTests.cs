using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class FinanceOriginalDeliveryTests(AspireFixture fixture, ITestOutputHelper output)
{
    [Fact]
    public async Task OriginalAccountOutboxDeliveriesDoNotCreateFinanceQuarantine()
    {
        var identity = new IdentityProbe(fixture);
        var teller = await identity.TokenAsync("demobank", "teller");
        await using var durability = new DurabilityProbe(fixture);
        await durability.StartCaptureAsync();
        await durability.AssertFinanceFactBindingsAsync();
        var accountId = await identity.OpenAsync("demobank", teller);
        await durability.WaitForJournalAsync("demobank", accountId);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/accounts/{accountId}/deposits")
        {
            Content = JsonContent.Create(new
            {
                amount = 5m, currency = "USD", businessDate = SyntheticTestData.BusinessDate
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", teller);
        request.Headers.Add("Idempotency-Key", SyntheticTestData.NewUniqueResourceName("original-delivery"));
        using var response = await fixture.Accounts.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var deposit = await response.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        var transactionId = deposit!.RootElement.GetProperty("transactionId").GetGuid();
        await durability.WaitForJournalAsync("demobank", transactionId);

        var messages = await durability.CaptureAllAsync("accounts-demobank");
        foreach (var (type, sourceId) in new[]
                 {
                     ("CoreBanking.Contracts.AccountOpened", accountId),
                     ("CoreBanking.Contracts.V1.AccountTransactionPostedV1", transactionId)
                 })
        {
            var fact = Assert.Single(messages, message =>
            {
                if (message?["properties"]?["type"]?.GetValue<string>() != type) return false;
                using var payload = JsonDocument.Parse(message["payload"]!.GetValue<string>());
                return payload.RootElement.GetProperty("accountId").GetGuid() == accountId;
            });
            var properties = fact!["properties"]!;
            var headers = properties["headers"]!;
            Assert.Equal(sourceId.ToString("D"), headers["source_event_id"]!.GetValue<string>());
            using var body = JsonDocument.Parse(fact["payload"]!.GetValue<string>());
            Assert.Equal("demobank", body.RootElement.GetProperty("tenantId").GetString());
            if (sourceId == transactionId)
                Assert.Equal(transactionId, body.RootElement.GetProperty("sourceEventId").GetGuid());
            var id = Guid.Parse(properties["message_id"]!.GetValue<string>());
            output.WriteLine($"Original envelope {id:D}, type {properties["type"]!.GetValue<string>()}");
            await durability.WaitForHandledAsync(id);
            foreach (var database in new[] { "finance-master", "finance-demobank", "finance-harborcu" })
            {
                await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(database));
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                await using var command = new NpgsqlCommand("""
                    select exception_type from wolverine_dead_letters where id = @id
                    """, connection);
                command.Parameters.AddWithValue("id", id);
                var rejection = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
                Assert.True(rejection is null, $"{database}, envelope {id:D}: {rejection}");
            }
        }
    }
}
