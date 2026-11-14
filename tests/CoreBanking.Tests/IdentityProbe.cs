using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

internal sealed class IdentityProbe(AspireFixture fixture)
{
    private static readonly TimeSpan FinanceHttpRequestTimeout = TimeSpan.FromSeconds(20);
    private readonly ProductProbe _products = new(fixture);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private static readonly string[] Resources =
    [
        "accounts-master", "accounts-demobank", "accounts-harborcu",
        "finance-master", "finance-demobank", "finance-harborcu",
        "party-master", "party-demobank", "party-harborcu",
        "products-master", "products-demobank", "products-harborcu"
    ];
    private readonly Dictionary<string, string> _snapshotAuditorTokens = new(StringComparer.Ordinal);

    public static string User(string tenant, string role) => $"{role}{(tenant == "demobank" ? "1" : "2")}";

    public Task<string> TokenAsync(string tenant, string role, string client = "core-banking-api") =>
        DemoIdentity.Load(tenant).GetAccessTokenAsync(fixture.Keycloak, User(tenant, role), client);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await fixture.Accounts.SendAsync(request, Cancellation);
    }

    public async Task<HttpResponseMessage> SendFinanceAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (method == HttpMethod.Post && path is "/api/ops/eod" or "/api/finance/periods/close" or "/api/finance/statements")
            request.Headers.Add("Idempotency-Key", ProcessTestKey.For(body));
        return await fixture.Finance.SendAsync(request, Cancellation);
    }

    public async Task AssertFinanceHttpRecoveredAsync(string tenant)
    {
        fixture.AssertFinanceRunning();
        using (var healthRequest = new HttpRequestMessage(HttpMethod.Get, "/health"))
        using (var health = await SendFinanceWithTimeoutAsync(healthRequest))
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var auditor = await TokenAsync(tenant, "auditor");
        HttpStatusCode? lastStatus = null;
        var lastProjectionState = "not yet returned";
        try
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/finance/trial-balance");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auditor);
                using var response = await SendFinanceWithTimeoutAsync(request);
                lastStatus = response.StatusCode;
                if (response.StatusCode != HttpStatusCode.OK) return false;

                using var body = await JsonDocument.ParseAsync(
                    await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
                var root = body.RootElement;
                var responseTenant = root.GetProperty("tenantId").GetString();
                var isCurrent = root.GetProperty("isCurrent").GetBoolean();
                var position = root.GetProperty("projectionPosition").GetInt64();
                var target = root.GetProperty("projectionTargetPosition").GetInt64();
                lastProjectionState =
                    $"tenant={responseTenant}, current={isCurrent}, position={position}, target={target}";
                return responseTenant == tenant && isCurrent && position >= target;
            }, $"Finance authenticated trial-balance HTTP and projection recovery for {tenant}");
        }
        catch (TimeoutException exception) when (
            lastStatus is not null &&
            exception.Message.Contains("did not complete within 90 seconds.", StringComparison.Ordinal))
        {
            throw new TimeoutException(
                $"{exception.Message} Last trial-balance HTTP status: {(int)lastStatus.Value}; " +
                $"last projection response: {lastProjectionState}.", exception);
        }
        fixture.AssertFinanceRunning();
    }

    private async Task<HttpResponseMessage> SendFinanceWithTimeoutAsync(HttpRequestMessage request)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FinanceHttpRequestTimeout);
        try
        {
            return await fixture.Finance.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException exception) when (!Cancellation.IsCancellationRequested)
        {
            var requestUri = request.RequestUri
                ?? throw new InvalidOperationException("The Finance request does not have a URI.");
            var target = requestUri.IsAbsoluteUri
                ? requestUri
                : new Uri(fixture.Finance.BaseAddress!, requestUri);
            throw new TimeoutException(
                $"Finance HTTP request to {target} did not respond within {FinanceHttpRequestTimeout.TotalSeconds:0} seconds.",
                exception);
        }
    }

    public static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        if (response.StatusCode == expected) return;
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        var diagnostics = body.Split('\n')
            .Where(line => line.TrimStart().StartsWith("at ", StringComparison.Ordinal))
            .Take(12)
            .Select(line => System.Text.RegularExpressions.Regex.Replace(line,
                @"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", "[REDACTED]"));
        var exceptionType = System.Text.RegularExpressions.Regex.Match(body,
            @"\A[A-Za-z_][A-Za-z0-9_.`]*(?:Exception|Error)(?=:)").Value;
        var exceptionMessage = "[omitted]";
        if (exceptionType == "Wolverine.Configuration.InvalidServiceLocationException")
        {
            exceptionMessage = body.Split('\n', 2)[0][(exceptionType.Length + 1)..].Trim();
            exceptionMessage = System.Text.RegularExpressions.Regex.Replace(exceptionMessage,
                @"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", "[REDACTED]");
            exceptionMessage = System.Text.RegularExpressions.Regex.Replace(exceptionMessage,
                @"(?i)(password|client_secret|authorization|access_token|refresh_token)\s*[:=]\s*[^\s;,]+",
                "$1=[REDACTED]");
            exceptionMessage = System.Text.RegularExpressions.Regex.Replace(exceptionMessage,
                @"(?i)(?:amqps?|https?|postgres(?:ql)?)://[^\s]+", "[REDACTED URI]");
        }
        Assert.Fail($"Expected HTTP {(int)expected}; received {(int)response.StatusCode}. " +
            $"Exception type: {exceptionType}. Service-location message: {exceptionMessage}. " +
            "Stack frames only (response headers/other body values omitted):" +
            Environment.NewLine + string.Join(Environment.NewLine, diagnostics));
    }

    public async Task<Guid> OpenAsync(string tenant, string token, object? body = null)
    {
        var partyId = PartyProbe.GetPartyId(body) ?? Guid.NewGuid();
        var registrarToken = await TokenAsync(tenant, "teller");
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync(tenant, registrarToken, partyId);
        await parties.WaitForAccountEligibilityAsync(tenant, partyId, eligible: true);
        var product = await _products.EnsurePublishedAsync(tenant);
        var requestBody = ProductProbe.AddSelection(
            PartyProbe.AddPartyId(body ?? new { openingAmount = 19m, currency = "USD" }, partyId), product);
        using var response = await SendAsync(HttpMethod.Post, $"/api/tenants/{tenant}/accounts", token, requestBody);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await response.Content.ReadFromJsonAsync<JsonDocument>(Cancellation);
        var id = json!.RootElement.GetProperty("id").GetGuid();
        await using var durability = new DurabilityProbe(fixture);
        await durability.WaitForJournalAsync(tenant, id);
        return id;
    }

    public async Task AssertDeniedWithoutWritesAsync(Func<Task> action)
    {
        var before = await SnapshotAsync();
        await action();
        Assert.Equal(before, await SnapshotAsync(settleOutboxes: false));
    }

    public async Task<string[]> SnapshotAsync(bool settleOutboxes = true)
    {
        if (settleOutboxes)
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                foreach (var resource in Resources)
                    if ((long)(await ScalarAsync(resource, "select count(*) from wolverine_outgoing_envelopes"))! != 0)
                        return false;
                return true;
            }, "Drain committed outboxes before comparing rejected operations");
            // Outbox delivery can finish before the independent Accounts projection daemon.
            await DurabilityProbe.UntilAsync(async () =>
            {
                foreach (var resource in new[] { "accounts-demobank", "accounts-harborcu" })
                    if ((long)(await ScalarAsync(resource, """
                        select count(*) from mt_streams s
                        left join mt_doc_accountbalancereadmodel b on b.id = s.id
                        where exists (
                            select 1 from mt_events e
                            where e.stream_id = s.id and e.type = 'account_opened'
                        )
                          and coalesce((b.data->>'StreamVersion')::bigint, 0) < s.version
                        """))! != 0)
                        return false;
                return true;
            }, "Accounts balance projections caught up to committed streams before rejected-operation snapshot");
            foreach (var tenant in new[] { "demobank", "harborcu" })
            {
                if (!_snapshotAuditorTokens.TryGetValue(tenant, out var auditor))
                {
                    auditor = await TokenAsync(tenant, "auditor");
                    _snapshotAuditorTokens.Add(tenant, auditor);
                }

                await DurabilityProbe.UntilAsync(async () =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/finance/trial-balance");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auditor);
                    using var response = await SendFinanceWithTimeoutAsync(request);
                    if (response.StatusCode != HttpStatusCode.OK) return false;

                    using var body = await JsonDocument.ParseAsync(
                        await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
                    var root = body.RootElement;
                    return root.GetProperty("tenantId").GetString() == tenant &&
                           root.GetProperty("isCurrent").GetBoolean() &&
                           root.GetProperty("projectionPosition").GetInt64() >=
                           root.GetProperty("projectionTargetPosition").GetInt64();
                }, $"Finance trial-balance projection for {tenant} caught up before rejected-operation snapshot");
            }
        }
        var snapshot = new List<string>();
        foreach (var resource in Resources)
        {
            await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
            await connection.OpenAsync(Cancellation);
            var tables = new List<string>();
            await using (var query = new NpgsqlCommand("""
                select tablename from pg_tables where schemaname = 'public'
                and (tablename in ('mt_events', 'mt_streams', 'wolverine_outgoing_envelopes')
                     or starts_with(tablename, 'mt_doc_')) order by tablename
                """, connection))
            await using (var reader = await query.ExecuteReaderAsync(Cancellation))
                while (await reader.ReadAsync(Cancellation)) tables.Add(reader.GetString(0));
            foreach (var table in tables)
            {
                var quoted = new NpgsqlCommandBuilder().QuoteIdentifier(table);
                await using var rows = new NpgsqlCommand($"select coalesce(jsonb_agg(body order by body::text), '[]'::jsonb)::text from (select to_jsonb(t) as body from {quoted} t) s", connection);
                snapshot.Add($"{resource}.{table}:{await rows.ExecuteScalarAsync(Cancellation)}");
            }
        }
        return snapshot.ToArray();
    }

    public async Task<object?> ScalarAsync(string resource, string sql, Guid? id = null)
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        if (id is not null) command.Parameters.AddWithValue("id", id.Value);
        return await command.ExecuteScalarAsync(Cancellation);
    }

    public async Task WaitForRejectedAsync(Guid messageId)
    {
        await DurabilityProbe.UntilAsync(async () =>
        {
            foreach (var resource in new[] { "finance-master", "finance-demobank", "finance-harborcu" })
            {
                if (await ScalarAsync(resource,
                        "select exception_message from wolverine_dead_letters where id = @id", messageId) is not string reason)
                    continue;
                Assert.False(string.IsNullOrWhiteSpace(reason));
                return true;
            }
            return false;
        }, "Exact rejected envelope in durable poison storage");
    }


    public async Task WaitForRejectedAccountMessageAsync(Guid messageId)
    {
        await DurabilityProbe.UntilAsync(async () =>
        {
            foreach (var resource in new[] { "accounts-master", "accounts-demobank", "accounts-harborcu" })
            {
                if (await ScalarAsync(resource,
                        "select exception_message from wolverine_dead_letters where id = @id", messageId) is not string reason)
                    continue;
                Assert.False(string.IsNullOrWhiteSpace(reason));
                return true;
            }
            return false;
        }, "Exact rejected Party eligibility envelope in Accounts poison storage");
    }

    public async Task WaitForRejectedPartyCommandAsync(Guid messageId)
    {
        await DurabilityProbe.UntilAsync(async () =>
        {
            if (await ScalarAsync("party-master",
                    "select exception_message from wolverine_dead_letters where id = @id", messageId) is not string reason)
                return false;
            Assert.Contains("Local onboarding commands cannot arrive over RabbitMQ", reason, StringComparison.Ordinal);
            return true;
        }, "Exact broker-injected local Party command in Party master poison storage");
    }

    public static JsonDocument Claims(string token)
    {
        var segment = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        return JsonDocument.Parse(Convert.FromBase64String(segment.PadRight((segment.Length + 3) / 4 * 4, '=')));
    }
}
