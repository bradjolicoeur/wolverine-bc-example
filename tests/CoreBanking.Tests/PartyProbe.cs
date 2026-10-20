using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using System.Text.Json.Nodes;
using Aspire.Hosting.Testing;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

internal sealed class PartyProbe(AspireFixture fixture) : IAsyncDisposable
{
    private HttpClient? _management;
    private readonly string _queue = $"test-e2-party-{Guid.NewGuid():N}";
    private string QueueUrl => $"/api/queues/%2F/{_queue}";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static Guid? GetPartyId(object? body)
    {
        if (body is null) return null;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(body));
        return json.RootElement.ValueKind == JsonValueKind.Object &&
               json.RootElement.TryGetProperty("partyId", out var property) &&
               property.ValueKind == JsonValueKind.String && property.TryGetGuid(out var partyId)
            ? partyId
            : null;
    }

    public static JsonObject AddPartyId(object body, Guid partyId)
    {
        var json = JsonNode.Parse(JsonSerializer.Serialize(body))?.AsObject()
            ?? throw new InvalidOperationException("Account request must serialize as a JSON object.");
        json["partyId"] = partyId;
        return json;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await fixture.Party.SendAsync(request, Cancellation);
    }

    public async Task<Guid> RegisterAsync(string tenant, string token, Guid partyId, bool approve = true)
    {
        using var response = await SendAsync(HttpMethod.Post, $"/api/tenants/{tenant}/parties", token,
            new
            {
                partyId,
                syntheticName = approve ? "SYNTHETIC APPROVE tester" : "SYNTHETIC REJECT tester",
                syntheticDocument = $"DEMO-{(approve ? "APPROVE" : "REJECT")}-{partyId:N}"
            });
        if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.Conflict))
        {
            var content = await response.Content.ReadAsStringAsync(Cancellation);
            throw new InvalidOperationException($"Party registration returned {(int)response.StatusCode}: {content}");
        }
        if (response.StatusCode == HttpStatusCode.Conflict)
            return partyId;
        using var result = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation)
            ?? throw new InvalidOperationException("Party registration returned no JSON body.");
        return result.RootElement.GetProperty("onboardingCaseId").GetGuid();
    }

    public async Task EnsureEligibleAsync(string tenant, string token, Guid partyId)
    {
        using (var current = await SendAsync(HttpMethod.Get,
                   $"/api/tenants/{tenant}/parties/{partyId}/onboarding", token))
        {
            if (current.StatusCode == HttpStatusCode.OK)
            {
                using var status = await JsonDocument.ParseAsync(
                    await current.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
                var state = status.RootElement.GetProperty("state").GetString();
                if (state is "Eligible" or "Approved") return;
                if (state == "Ineligible")
                    throw new InvalidOperationException($"Party {partyId} exists but is ineligible.");
            }
            else if (current.StatusCode != HttpStatusCode.NotFound)
                throw new InvalidOperationException($"Onboarding lookup returned {(int)current.StatusCode}.");
        }

        await RegisterAsync(tenant, token, partyId);
        using var projected = await WaitForStatusAsync(tenant, partyId, token, status =>
            status.GetProperty("state").GetString() is "Eligible" or "Approved");
    }

    public async Task WaitForAccountEligibilityAsync(string tenant, Guid partyId, bool eligible)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var accountsConnection = await fixture.GetConnectionStringAsync($"accounts-{tenant}")
                ?? throw new InvalidOperationException($"Missing Accounts connection for {tenant}.");
            await using var connection = new NpgsqlConnection(accountsConnection);
            await connection.OpenAsync(Cancellation);
            await using var command = new NpgsqlCommand(
                "select data::text from mt_doc_eligibleparty where id = @id", connection);
            command.Parameters.AddWithValue("id", partyId);
            var row = await command.ExecuteScalarAsync(Cancellation) as string;
            if (row is not null)
            {
                using var document = JsonDocument.Parse(row);
                var eligibility = document.RootElement.EnumerateObject()
                    .FirstOrDefault(property => property.Name.Equals("isEligible", StringComparison.OrdinalIgnoreCase));
                if (eligibility.Value.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                    eligibility.Value.GetBoolean() == eligible)
                    return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }
        throw new TimeoutException($"Accounts did not project Party {partyId} as {(eligible ? "eligible" : "ineligible")} for {tenant}.");
    }

    public async Task StartCaptureAsync()
    {
        _management = fixture.Application.CreateHttpClient("rabbitmq", "management");
        var rabbit = new Uri(await fixture.GetConnectionStringAsync("rabbitmq")
            ?? throw new InvalidOperationException("Missing RabbitMQ connection."));
        _management.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(rabbit.UserInfo))));
        using var declared = await _management.PutAsJsonAsync(QueueUrl,
            new { durable = true, auto_delete = false, arguments = new { } }, Cancellation);
        declared.EnsureSuccessStatusCode();
        using var wildcard = await _management.PostAsJsonAsync($"/api/bindings/%2F/e/party.events/q/{_queue}",
            new { routing_key = "#", arguments = new { } }, Cancellation);
        wildcard.EnsureSuccessStatusCode();
        using var defaultRoute = await _management.PostAsJsonAsync($"/api/bindings/%2F/e/party.events/q/{_queue}",
            new { routing_key = "", arguments = new { } }, Cancellation);
        defaultRoute.EnsureSuccessStatusCode();
    }

    public async Task<JsonObject> CaptureAsync()
    {
        JsonObject? captured = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await _management!.PostAsJsonAsync($"{QueueUrl}/get",
                new { count = 1, ackmode = "ack_requeue_false", encoding = "auto", truncate = 100000 }, Cancellation);
            response.EnsureSuccessStatusCode();
            var items = await response.Content.ReadFromJsonAsync<JsonArray>(Cancellation);
            captured = items is null || items.Count == 0 ? null : items[0]!.AsObject();
            if (captured is not null) return captured;
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }
        throw new TimeoutException("No Party eligibility message reached the capture queue.");
    }

    public async Task<string[]> ReadPartyEventsAsync(string tenant, Guid partyId)
    {
        var partyConnection = await fixture.GetConnectionStringAsync($"party-{tenant}")
            ?? throw new InvalidOperationException($"Missing Party connection for {tenant}.");
        await using var connection = new NpgsqlConnection(partyConnection);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(
            "select to_jsonb(e)::text from mt_events e where stream_id = @id order by seq_id", connection);
        command.Parameters.AddWithValue("id", partyId);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var events = new List<string>();
        while (await reader.ReadAsync(Cancellation)) events.Add(reader.GetString(0));
        return events.ToArray();
    }

    public async Task<JsonDocument> WaitForStatusAsync(
        string tenant, Guid partyId, string token, Func<JsonElement, bool>? predicate = null)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        Exception? lastFailure = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var response = await SendAsync(HttpMethod.Get,
                    $"/api/tenants/{tenant}/parties/{partyId}/onboarding", token);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    var document = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
                    if (document is not null && (predicate is null || predicate(document.RootElement)))
                        return document;
                    document?.Dispose();
                }
                else if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    lastFailure = new HttpRequestException($"Onboarding status returned {(int)response.StatusCode}.");
                }
            }
            catch (HttpRequestException exception)
            {
                lastFailure = exception;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }
        throw new TimeoutException($"Party {partyId} did not reach the expected projected onboarding state.", lastFailure);
    }

    public async ValueTask DisposeAsync()
    {
        if (_management is null) return;
        using var response = await _management.DeleteAsync(QueueUrl, Cancellation);
        response.EnsureSuccessStatusCode();
        _management.Dispose();
    }
}
