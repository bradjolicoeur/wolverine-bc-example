using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class AccountWalkingSkeletonTests(AspireFixture fixture)
{
    [Fact]
    public async Task TellerOpensAccountAndFinancePostsOneBalancedJournalWithActorMetadata()
    {
        var identity = DemoIdentity.Load();
        var token = await identity.GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var partyId = Guid.NewGuid();
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync("demobank", token, partyId);
        await parties.WaitForAccountEligibilityAsync("demobank", partyId, eligible: true);
        var product = await new ProductProbe(fixture).EnsurePublishedAsync("demobank");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/accounts")
        {
            Content = JsonContent.Create(ProductProbe.AddSelection(PartyProbe.AddPartyId(
                new { openingAmount = 100.00m, currency = "USD" }, partyId), product))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var opened = await fixture.Accounts.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        Assert.NotNull(opened.Headers.Location);
        using var body = await JsonDocument.ParseAsync(await opened.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken), cancellationToken: TestContext.Current.CancellationToken);
        var id = body.RootElement.GetProperty("id").GetGuid();
        Assert.EndsWith($"/api/accounts/{id}", opened.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/accounts/{id}");
        getRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var fetched = await fixture.Accounts.SendAsync(getRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        using var account = await JsonDocument.ParseAsync(await fetched.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(id, account.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(100.00m, account.RootElement.GetProperty("openingAmount").GetDecimal());
        Assert.Equal("USD", account.RootElement.GetProperty("currency").GetString());
        Assert.Equal("Open", account.RootElement.GetProperty("status").GetString());

        var accountsConnection = await fixture.GetConnectionStringAsync("accounts-demobank")
            ?? throw new InvalidOperationException("Aspire did not expose the Accounts tenant database connection string.");
        var accountEvent = await ReadEventAsync(accountsConnection, id, waitForEvent: false);
        Assert.NotNull(accountEvent);
        using (var eventRow = JsonDocument.Parse(accountEvent!))
        {
            Assert.True(ContainsNamedValue(eventRow.RootElement,
                    ["actor", "username", "lastmodifiedby", "preferredusername"], "teller1"),
                "Expected teller actor metadata on the AccountOpened event.");
            Assert.True(ContainsNamedValue(eventRow.RootElement, ["issuer"], "http://localhost:18080/realms/demobank"),
                "Expected validated issuer metadata on the AccountOpened event.");
            Assert.True(ContainsNamedValue(eventRow.RootElement, ["tenantid", "tenant_id"], "demobank"),
                "Expected canonical tenant metadata on the AccountOpened event.");
            var headers = eventRow.RootElement.GetProperty("headers");
            Assert.False(string.IsNullOrWhiteSpace(headers.GetProperty("actor_id").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(eventRow.RootElement.GetProperty("causation_id").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(eventRow.RootElement.GetProperty("correlation_id").GetString()));
            Assert.DoesNotContain(token, accountEvent!, StringComparison.Ordinal);
        }

        var financeConnection = await fixture.GetConnectionStringAsync("finance-demobank")
            ?? throw new InvalidOperationException("Aspire did not expose the Finance tenant database connection string.");
        var journal = await WaitForFinanceJournalAsync(financeConnection, id);
        Assert.Single(journal);
        var (eventType, data) = journal[0];
        Assert.Equal("gljournalposted", eventType.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant());
        using var journalEvent = JsonDocument.Parse(data);
        var signedLines = FindSignedLineAmounts(journalEvent.RootElement);
        Assert.Equal(2, signedLines.Count);
        Assert.Contains(signedLines, amount => amount > 0);
        Assert.Contains(signedLines, amount => amount < 0);
        Assert.Equal(0m, signedLines.Sum());

        var financeEvent = await ReadEventAsync(financeConnection, id, waitForEvent: false);
        Assert.NotNull(financeEvent);
        using var financeRow = JsonDocument.Parse(financeEvent!);
        Assert.Equal("teller1", financeRow.RootElement.GetProperty("user_name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(financeRow.RootElement.GetProperty("headers").GetProperty("actor_id").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(financeRow.RootElement.GetProperty("causation_id").GetString()));
        using var accountRow = JsonDocument.Parse(accountEvent!);
        Assert.Equal(accountRow.RootElement.GetProperty("correlation_id").GetString(),
            financeRow.RootElement.GetProperty("correlation_id").GetString());
        Assert.DoesNotContain(token, financeEvent!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AccountEndpointsRejectAnonymousAndAuditorWrites()
    {
        using var anonymousWrite = await fixture.Accounts.PostAsJsonAsync("/api/accounts", new { openingAmount = 1m, currency = "USD" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousWrite.StatusCode);

        using var anonymousRead = await fixture.Accounts.GetAsync("/api/accounts/00000000-0000-0000-0000-000000000001", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousRead.StatusCode);

        var identity = DemoIdentity.Load();
        var auditorToken = await identity.GetAccessTokenAsync(fixture.Keycloak, "auditor1");
        using var auditorRequest = new HttpRequestMessage(HttpMethod.Post, "/api/accounts")
        {
            Content = JsonContent.Create(new { openingAmount = 1m, currency = "USD" })
        };
        auditorRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auditorToken);
        using var auditorResponse = await fixture.Accounts.SendAsync(auditorRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, auditorResponse.StatusCode);
    }

    [Theory]
    [InlineData(-1, "USD", "OpeningAmount")]
    [InlineData(1.001, "USD", "OpeningAmount")]
    [InlineData(1, "US", "Currency")]
    [InlineData(1, "USDD", "Currency")]
    [InlineData(1, "123", "Currency")]
    [InlineData(1, "usd", "Currency")]
    [InlineData(1, "GBP", "Currency")]
    [InlineData(1, null, "Currency")]
    public async Task InvalidOpeningInputReturnsValidationProblemWithoutWrites(
        double amount, string? currency, string errorField)
    {
        var identity = DemoIdentity.Load();
        var token = await identity.GetAccessTokenAsync(fixture.Keycloak, "teller1");
        var partyId = Guid.NewGuid();
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync("demobank", token, partyId);
        await parties.WaitForAccountEligibilityAsync("demobank", partyId, eligible: true);
        var connectionString = await fixture.GetConnectionStringAsync("accounts-demobank")
            ?? throw new InvalidOperationException("Missing Accounts tenant connection string.");
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand("select count(*) from mt_events", connection);
        var before = await count.ExecuteScalarAsync(TestContext.Current.CancellationToken);

        var product = await new ProductProbe(fixture).EnsurePublishedAsync("demobank");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/accounts")
        {
            Content = JsonContent.Create(ProductProbe.AddSelection(PartyProbe.AddPartyId(
                new { openingAmount = (decimal)amount, currency }, partyId), product))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await fixture.Accounts.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(400, problem.RootElement.GetProperty("status").GetInt32());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(errorField, out _));
        Assert.Equal(before, await count.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    private static async Task<string?> ReadEventAsync(string connectionString, Guid streamId, bool waitForEvent)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var deadline = waitForEvent ? DateTimeOffset.UtcNow.AddSeconds(30) : DateTimeOffset.UtcNow;

        do
        {
            await using var command = new NpgsqlCommand(
                "select to_jsonb(e)::text from mt_events e where stream_id = @streamId limit 1", connection);
            command.Parameters.AddWithValue("streamId", streamId);
            var result = await command.ExecuteScalarAsync() as string;
            if (result is not null)
            {
                return result;
            }
            if (!waitForEvent)
            {
                return null;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        while (DateTimeOffset.UtcNow < deadline);

        return null;
    }

    private static async Task<List<(string Type, string Data)>> WaitForFinanceJournalAsync(string connectionString, Guid streamId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);

        do
        {
            var events = new List<(string Type, string Data)>();
            await using var command = new NpgsqlCommand(
                "select type, data::text from mt_events where stream_id = @streamId", connection);
            command.Parameters.AddWithValue("streamId", streamId);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                events.Add((reader.GetString(0), reader.GetString(1)));
            }
            if (events.Count > 0)
            {
                return events;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        while (DateTimeOffset.UtcNow < deadline);

        Assert.Fail("Finance did not append a GL journal event within 30 seconds.");
        return [];
    }

    private static bool ContainsNamedValue(JsonElement element, string[] names, string expected)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var normalizedName = property.Name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
                if (names.Contains(normalizedName, StringComparer.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    property.Value.GetString() == expected)
                {
                    return true;
                }
                if (ContainsNamedValue(property.Value, names, expected))
                {
                    return true;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            return element.EnumerateArray().Any(child => ContainsNamedValue(child, names, expected));
        }

        return false;
    }

    private static List<decimal> FindSignedLineAmounts(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals("lines", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Array)
                {
                    var amounts = new List<decimal>();
                    foreach (var line in property.Value.EnumerateArray())
                    {
                        if (line.ValueKind != JsonValueKind.Object)
                            continue;
                        var amount = line.EnumerateObject().FirstOrDefault(p =>
                            p.Name.Equals("amount", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Equals("signedAmount", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Equals("value", StringComparison.OrdinalIgnoreCase));
                        if (amount.Value.ValueKind == JsonValueKind.Number && amount.Value.TryGetDecimal(out var signedAmount))
                            amounts.Add(signedAmount);
                    }
                    if (amounts.Count > 0)
                        return amounts;
                }

                var nested = FindSignedLineAmounts(property.Value);
                if (nested.Count > 0)
                    return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                var nested = FindSignedLineAmounts(child);
                if (nested.Count > 0)
                    return nested;
            }
        }

        return [];
    }
}
