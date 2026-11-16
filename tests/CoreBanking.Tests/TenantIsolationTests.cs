using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class TenantIsolationTests(AspireFixture fixture)
{
    private static readonly string[] Tenants = ["demobank", "harborcu"];

    [Theory]
    [InlineData("demobank", "harborcu")]
    [InlineData("harborcu", "demobank")]
    public async Task AccountAndBalancedJournalExistOnlyInTheIssuingBanksDatabases(string owner, string other)
    {
        var token = await DemoIdentity.Load(owner).GetAccessTokenAsync(fixture.Keycloak, Teller(owner));
        var otherToken = await DemoIdentity.Load(other).GetAccessTokenAsync(fixture.Keycloak, Teller(other));
        var partyId = Guid.NewGuid();
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync(owner, token, partyId);
        await parties.WaitForAccountEligibilityAsync(owner, partyId, eligible: true);
        var product = await new ProductProbe(fixture).EnsurePublishedAsync(owner);
        using var open = Authorized(HttpMethod.Post, "/api/accounts", token);
        open.Content = JsonContent.Create(ProductProbe.AddSelection(PartyProbe.AddPartyId(
            new { openingAmount = 123.45m, currency = "USD" }, partyId), product));
        using var opened = await fixture.Accounts.SendAsync(open, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        using var result = await opened.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        var id = result.RootElement.GetProperty("id").GetGuid();

        using var ownRead = Authorized(HttpMethod.Get, $"/api/accounts/{id}", token);
        using var ownResponse = await fixture.Accounts.SendAsync(ownRead, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
        using var account = await ownResponse.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        Assert.NotNull(account);
        Assert.Equal(id, account.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(123.45m, account.RootElement.GetProperty("openingAmount").GetDecimal());
        Assert.Equal("USD", account.RootElement.GetProperty("currency").GetString());
        Assert.Equal("Open", account.RootElement.GetProperty("status").GetString());
        using var scopedRead = Authorized(HttpMethod.Get, $"/api/tenants/{owner}/accounts/{id}", token);
        using var scopedResponse = await fixture.Accounts.SendAsync(scopedRead, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, scopedResponse.StatusCode);
        using var scopedAccount = await scopedResponse.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        Assert.NotNull(scopedAccount);
        Assert.Equal(id, scopedAccount.RootElement.GetProperty("id").GetGuid());

        using var foreignRead = Authorized(HttpMethod.Get, $"/api/accounts/{id}", otherToken);
        using var foreignResponse = await fixture.Accounts.SendAsync(foreignRead, TestContext.Current.CancellationToken);
        Assert.Contains(foreignResponse.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
        Assert.DoesNotContain(id.ToString(), await foreignResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var accountEvents = await ReadStreamAsync($"accounts-{owner}", id);
        Assert.Equal(2, accountEvents.Count);
        var accountOpened = Assert.Single(accountEvents, eventJson => EventType(eventJson, "AccountOpened"));
        var displayReference = Assert.Single(accountEvents,
            eventJson => EventType(eventJson, "AccountDisplayReferenceAssigned"));
        AssertAudit(accountOpened, owner);
        AssertAudit(displayReference, owner);
        using (var referenceEvent = JsonDocument.Parse(displayReference))
        {
            var reference = Property(referenceEvent.RootElement.GetProperty("data"), "reference").GetString();
            Assert.Matches("^[0-9]{4}$", reference);
        }
        var financeEvents = await WaitForJournalAsync($"finance-{owner}", id);
        Assert.Single(financeEvents);
        AssertAudit(financeEvents[0], owner);
        using var journal = JsonDocument.Parse(financeEvents[0]);
        var data = journal.RootElement.GetProperty("data");
        Assert.Equal(id, Property(data, "accountId").GetGuid());
        Assert.Equal("USD", Property(data, "currency").GetString());
        var amounts = Property(data, "lines").EnumerateArray()
            .Select(line => Property(line, "amount").GetDecimal()).ToArray();
        Assert.Equal(2, amounts.Length);
        Assert.Contains(123.45m, amounts);
        Assert.Contains(-123.45m, amounts);
        Assert.Equal(0m, amounts.Sum());

        Assert.Empty(await ReadStreamAsync($"accounts-{other}", id));
        Assert.Empty(await ReadStreamAsync($"finance-{other}", id));
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task DiscoveryIssuerMatchesEachBanksSignedToken(string tenant)
    {
        var identity = DemoIdentity.Load(tenant);
        var token = await identity.GetAccessTokenAsync(fixture.Keycloak, Teller(tenant));
        using var discovery = await fixture.Keycloak.GetAsync(
            $"/realms/{identity.Realm}/.well-known/openid-configuration", TestContext.Current.CancellationToken);
        discovery.EnsureSuccessStatusCode();
        using var configuration = await discovery.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        Assert.NotNull(configuration);
        var expectedIssuer = $"http://localhost:18080/realms/{identity.Realm}";
        Assert.Equal(expectedIssuer, configuration.RootElement.GetProperty("issuer").GetString());
        using var claims = ReadTokenClaims(token);
        Assert.Equal(expectedIssuer, claims.RootElement.GetProperty("iss").GetString());
        Assert.Equal(tenant, claims.RootElement.GetProperty("tenant_id").GetString());
    }

    [Fact]
    public async Task EveryContextAndTenantHasADistinctInitializedDatabase()
    {
        var databases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tenant in Tenants)
        foreach (var context in new[] { "accounts", "finance" })
        {
            var resource = $"{context}-{tenant}";
            var connectionString = await fixture.GetConnectionStringAsync(resource)
                ?? throw new InvalidOperationException($"Missing {resource} database resource.");
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(
                "select current_database(), to_regclass('public.mt_events')::text, " +
                "to_regclass('public.wolverine_incoming_envelopes')::text, " +
                "to_regclass('public.wolverine_outgoing_envelopes')::text", connection);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
            var database = reader.GetString(0);
            Assert.True(databases.Add(database), $"Database {database} was shared across context/tenant resources.");
            for (var column = 1; column <= 3; column++)
                Assert.False(reader.IsDBNull(column), $"Resource {resource} has no initialized event/inbox/outbox schema.");
        }
        Assert.Equal(4, databases.Count);
    }

    [Theory]
    [InlineData("core-banking-mismatched", "harborcu")]
    [InlineData("core-banking-unknown", "unknown-bank")]
    public async Task SignedTokenWithWrongCanonicalTenantCannotReadOrWriteAnyBank(string clientId, string claimedTenant)
    {
        var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1", clientId);
        using var claims = ReadTokenClaims(token);
        Assert.Equal("http://localhost:18080/realms/demobank", claims.RootElement.GetProperty("iss").GetString());
        Assert.Equal(claimedTenant, claims.RootElement.GetProperty("tenant_id").GetString());
        var before = await EventCountsAsync();

        using var post = Authorized(HttpMethod.Post, "/api/accounts", token);
        post.Content = JsonContent.Create(new { openingAmount = 42m, currency = "USD" });
        using var postResponse = await fixture.Accounts.SendAsync(post, TestContext.Current.CancellationToken);
        Assert.Contains(postResponse.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
        using var get = Authorized(HttpMethod.Get, $"/api/accounts/{Guid.NewGuid()}", token);
        using var getResponse = await fixture.Accounts.SendAsync(get, TestContext.Current.CancellationToken);
        Assert.Contains(getResponse.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
        Assert.Equal(before, await EventCountsAsync());
    }

    [Theory]
    [InlineData("demobank", "harborcu")]
    [InlineData("harborcu", "demobank")]
    [InlineData("demobank", "unknown-bank")]
    public async Task ValidRealmCannotSelectAnotherOrUnprovisionedTenantRoute(string realm, string routeTenant)
    {
        var token = await DemoIdentity.Load(realm).GetAccessTokenAsync(fixture.Keycloak, Teller(realm));
        var before = await EventCountsAsync();
        using var request = Authorized(HttpMethod.Post, $"/api/tenants/{routeTenant}/accounts", token);
        request.Content = JsonContent.Create(new { openingAmount = 42m, currency = "USD" });
        using var response = await fixture.Accounts.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var get = Authorized(HttpMethod.Get, $"/api/tenants/{routeTenant}/accounts/{Guid.NewGuid()}", token);
        using var getResponse = await fixture.Accounts.SendAsync(get, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, getResponse.StatusCode);
        Assert.Equal(before, await EventCountsAsync());
    }

    private async Task<long[]> EventCountsAsync()
    {
        var counts = new List<long>();
        foreach (var tenant in Tenants)
        foreach (var context in new[] { "accounts", "finance" })
        {
            var resource = $"{context}-{tenant}";
            var connectionString = await fixture.GetConnectionStringAsync(resource)
                ?? throw new InvalidOperationException($"Missing {resource} database resource.");
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand("select count(*) from mt_events", connection);
            counts.Add((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
        }
        return counts.ToArray();
    }

    private static string Teller(string tenant) => tenant == "harborcu" ? "teller2" : "teller1";

    private static bool EventType(string eventJson, string expected)
    {
        using var row = JsonDocument.Parse(eventJson);
        return row.RootElement.GetProperty("type").GetString()?
            .Replace("_", "", StringComparison.Ordinal)
            .Contains(expected, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.EnumerateObject().Single(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private static HttpRequestMessage Authorized(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task<List<string>> ReadStreamAsync(string resource, Guid id)
    {
        var connectionString = await fixture.GetConnectionStringAsync(resource)
            ?? throw new InvalidOperationException($"Missing {resource} database resource.");
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "select to_jsonb(e)::text from mt_events e where stream_id = @id order by version", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var events = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            events.Add(reader.GetString(0));
        return events;
    }

    private async Task<List<string>> WaitForJournalAsync(string resource, Guid id)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        do
        {
            var events = await ReadStreamAsync(resource, id);
            if (events.Count > 0)
                return events;
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < deadline);
        Assert.Fail($"No Finance journal appeared for {resource} within 30 seconds.");
        return [];
    }

    private static void AssertAudit(string eventJson, string tenant)
    {
        using var row = JsonDocument.Parse(eventJson);
        var headers = row.RootElement.GetProperty("headers");
        Assert.Equal(tenant, headers.GetProperty("tenant_id").GetString());
        Assert.Equal($"http://localhost:18080/realms/{tenant}", headers.GetProperty("issuer").GetString());
        Assert.False(string.IsNullOrWhiteSpace(headers.GetProperty("actor_id").GetString()));
        Assert.Equal(Teller(tenant), row.RootElement.GetProperty("user_name").GetString());
    }

    private static JsonDocument ReadTokenClaims(string token)
    {
        var payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
        return JsonDocument.Parse(Convert.FromBase64String(payload));
    }
}
