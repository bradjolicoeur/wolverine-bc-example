using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.Testing;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

internal sealed class DurabilityProbe(AspireFixture fixture) : IAsyncDisposable
{
    private HttpClient? _management;
    private readonly Dictionary<string, Guid> _partyIds = new(StringComparer.Ordinal);
    private readonly ProductProbe _products = new(fixture);
    private readonly string _queue = $"test-e7-capture-{Guid.NewGuid():N}";
    private string QueueUrl => $"/api/queues/%2F/{_queue}";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async Task StartCaptureAsync()
    {
        _management = fixture.Application.CreateHttpClient("rabbitmq", "management");
        var rabbit = new Uri(await fixture.GetConnectionStringAsync("rabbitmq")
            ?? throw new InvalidOperationException("Missing Rabbit connection."));
        _management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(rabbit.UserInfo))));
        using var declared = await _management.PutAsJsonAsync(QueueUrl,
            new { durable = true, auto_delete = false, arguments = new { } }, Cancellation);
        declared.EnsureSuccessStatusCode();
        using var bound = await _management.PostAsJsonAsync($"/api/bindings/%2F/e/accounts.events.v2/q/{_queue}",
            new { routing_key = "#", arguments = new { } }, Cancellation);
        bound.EnsureSuccessStatusCode();
    }

    public async Task<JsonObject> CaptureAsync()
    {
        JsonObject? captured = null;
        await UntilAsync(async () =>
        {
            using var response = await _management!.PostAsJsonAsync($"{QueueUrl}/get",
                new { count = 1, ackmode = "ack_requeue_false", encoding = "auto", truncate = 100000 }, Cancellation);
            response.EnsureSuccessStatusCode();
            var items = await response.Content.ReadFromJsonAsync<JsonArray>(Cancellation);
            captured = items!.Count == 0 ? null : items[0]!.AsObject();
            return captured is not null;
        }, "Capture of the committed typed AccountOpened outbox message");
        return captured!;
    }

    public async Task AssertFinanceFactBindingsAsync()
    {
        using var response = await _management!.GetAsync(
            "/api/exchanges/%2F/accounts.events.v2/bindings/source", Cancellation);
        response.EnsureSuccessStatusCode();
        using var bindings = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
        foreach (var (queue, key) in new[]
                 {
                     ("finance.account-opened", "account-opened"),
                     ("finance.account-transactions", "account-transactions")
                 })
        {
            var keys = bindings!.RootElement.EnumerateArray()
                .Where(binding => binding.GetProperty("destination").GetString() == queue)
                .Select(binding => binding.GetProperty("routing_key").GetString()).ToArray();
            Assert.Equal(new[] { key }, keys);
        }
    }

    public async Task<JsonArray> CaptureAllAsync(string resource)
    {
        await UntilAsync(async () =>
            (long)(await ScalarAsync(resource, "select count(*) from wolverine_outgoing_envelopes"))! == 0,
            $"Outgoing messages drained from {resource}");
        using var response = await _management!.PostAsJsonAsync($"{QueueUrl}/get",
            new { count = 100, ackmode = "ack_requeue_false", encoding = "auto", truncate = 100000 }, Cancellation);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonArray>(Cancellation) ?? [];
    }

    public Task<Guid> PublishAsync(JsonObject captured) => BrokerPublisher.PublishAsync(fixture, captured);

    public async Task<(HttpStatusCode Status, string Body, Guid? Id)> OpenAsync(
        string token, string? key, decimal amount = 23m, bool forgedAudit = false)
    {
        using var claims = IdentityProbe.Claims(token);
        var tenant = claims.RootElement.GetProperty("tenant_id").GetString()
            ?? throw new InvalidOperationException("Authenticated token has no tenant_id claim.");
        var partyKey = $"{tenant}:{key ?? "<single-open>"}";
        if (!_partyIds.TryGetValue(partyKey, out var partyId))
        {
            partyId = Guid.NewGuid();
            _partyIds.Add(partyKey, partyId);
        }
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync(tenant, token, partyId);
        await parties.WaitForAccountEligibilityAsync(tenant, partyId, eligible: true);
        var product = await _products.EnsurePublishedAsync(tenant);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/accounts")
        {
            Content = JsonContent.Create(ProductProbe.AddSelection(PartyProbe.AddPartyId(
                new { openingAmount = amount, currency = "USD" }, partyId), product))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (forgedAudit)
        {
            foreach (var name in new[] { "actor", "actor_id", "issuer", "tenant", "tenant_id", "publisher" })
                request.Headers.Add(name, "untrusted-client-value");
            request.Headers.Add("X-Not-Allowlisted", "must-not-be-persisted");
        }
        using var response = await fixture.Accounts.SendAsync(request, Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        Guid? id = null;
        if (response.StatusCode == HttpStatusCode.Created)
        {
            using var parsed = JsonDocument.Parse(body);
            id = parsed.RootElement.GetProperty("id").GetGuid();
        }
        return (response.StatusCode, body, id);
    }

    public async Task WaitForJournalAsync(string tenant, Guid accountId) =>
        await UntilAsync(async () => await CountAsync($"finance-{tenant}", "mt_events", accountId) == 1,
            "Exactly one committed Finance journal");

    public async Task WaitForHandledAsync(Guid messageId)
    {
        try
        {
            await UntilAsync(async () =>
            {
                foreach (var resource in new[] { "finance-demobank", "finance-master" })
                    if (await ScalarAsync(resource,
                        "select count(*) from wolverine_incoming_envelopes where id = @id and status = 'Handled'", messageId) is long count && count == 1)
                        return true;
                return false;
            }, "Durable inbox acknowledgement for the precise broker envelope");
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"{exception.Message}{Environment.NewLine}{await DescribeDeliveryAsync(messageId)}", exception);
        }
    }

    public async Task<string> DescribeDeliveryAsync(Guid messageId)
    {
        var rows = new List<string>();
        foreach (var resource in new[] { "finance-demobank", "finance-harborcu", "finance-master" })
        foreach (var table in new[] { "wolverine_incoming_envelopes", "wolverine_dead_letters" })
        {
            var details = await ScalarAsync(resource, $"""
                select coalesce(jsonb_agg(jsonb_build_object(
                    'id', to_jsonb(e)->'id',
                    'status', to_jsonb(e)->'status',
                    'attempts', to_jsonb(e)->'attempts',
                    'attempt_count', to_jsonb(e)->'attempt_count',
                    'execution_time', to_jsonb(e)->'execution_time',
                    'owner_id', to_jsonb(e)->'owner_id',
                    'exception_type', to_jsonb(e)->'exception_type',
                    'exception_message', to_jsonb(e)->'exception_message',
                    'replayable', to_jsonb(e)->'replayable')), '[]'::jsonb)::text
                from {table} e where id = @id
                """, messageId);
            rows.Add($"{resource}.{table}: {details}");
        }
        return string.Join(Environment.NewLine, rows);
    }

    public async Task<string> WaitForDeadLetterAsync(Guid messageId)
    {
        string? database = null;
        await UntilAsync(async () =>
        {
            foreach (var resource in new[] { "finance-demobank", "finance-master" })
            {
                if (await ScalarAsync(resource,
                    "select to_jsonb(e)::text from wolverine_dead_letters e where id = @id", messageId) is not string row)
                    continue;
                using var json = JsonDocument.Parse(row);
                Assert.Equal(messageId, json.RootElement.GetProperty("id").GetGuid());
                Assert.Equal(typeof(Marten.Exceptions.ConcurrentUpdateException).FullName,
                    json.RootElement.GetProperty("exception_type").GetString());
                Assert.Equal("Write collision detected while commiting the transaction.",
                    json.RootElement.GetProperty("exception_message").GetString());
                database = resource;
                return true;
            }
            return false;
        }, "Exhausted message in Wolverine durable error storage");
        return database!;
    }

    public async Task<long> CountAsync(string resource, string table, Guid id) =>
        (long)(await ScalarAsync(resource, $"select count(*) from {table} where {(table == "mt_events" ? "stream_id" : "id")} = @id", id))!;

    public async Task<object?> ScalarAsync(string resource, string sql, Guid? id = null)
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        if (id is not null) command.Parameters.AddWithValue("id", id.Value);
        return await command.ExecuteScalarAsync(Cancellation);
    }

    public static async Task UntilAsync(Func<Task<bool>> predicate, string operation)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        do
        {
            if (await predicate()) return;
            await Task.Delay(200, Cancellation);
        } while (DateTimeOffset.UtcNow < deadline);
        throw new TimeoutException($"{operation} did not complete within 90 seconds.");
    }

    public async ValueTask DisposeAsync()
    {
        await _products.DisposeAsync();
        if (_management is null) return;
        try
        {
            using var deleted = await _management.DeleteAsync(QueueUrl, CancellationToken.None);
            deleted.EnsureSuccessStatusCode();
        }
        finally { _management.Dispose(); }
    }
}
