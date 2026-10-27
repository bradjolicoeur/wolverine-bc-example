using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Aspire.Hosting.Testing;
using CoreBanking.AppHost;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class PlatformSmokeTests(AspireFixture fixture)
{
    [Fact]
    public async Task KeycloakDiscoveryIssuerMatchesTheRealmIssuer()
    {
        using var response = await fixture.Keycloak.GetAsync("/realms/demobank/.well-known/openid-configuration", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var discovery = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("http://localhost:18080/realms/demobank", discovery.RootElement.GetProperty("issuer").GetString());
    }

    [Fact]
    public async Task AccountsHealthIsReady()
    {
        using var response = await fixture.Accounts.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task PingRequiresAuthenticationAndAcceptsSeededTeller()
    {
        using var anonymousResponse = await fixture.Accounts.GetAsync("/ping", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        var identity = DemoIdentity.Load();
        var token = await identity.GetAccessTokenAsync(fixture.Keycloak, "teller1");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ping");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var authenticatedResponse = await fixture.Accounts.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, authenticatedResponse.StatusCode);

        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        parts[2] = (parts[2][0] == 'A' ? "B" : "A") + parts[2][1..];
        using var tamperedRequest = new HttpRequestMessage(HttpMethod.Get, "/ping");
        tamperedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", string.Join('.', parts));
        using var tamperedResponse = await fixture.Accounts.SendAsync(tamperedRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, tamperedResponse.StatusCode);
    }

    [Fact]
    public async Task CritterWatchConsoleRespondsWithoutCommercialLicense()
    {
        using var response = await fixture.CritterWatch.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CritterWatchReceivesAllMonitoredServiceRegistrations()
    {
        var expectedServices = new[]
        {
            "CoreBanking.Accounts.Api",
            "CoreBanking.Accruals.Service",
            "CoreBanking.Finance.Service",
            "CoreBanking.Party.Api",
            "CoreBanking.Products.Service"
        };
        var expectedControlQueues = new[]
        {
            "rabbitmq://queue/accounts",
            "rabbitmq://queue/accruals",
            "rabbitmq://queue/finance",
            "rabbitmq://queue/party",
            "rabbitmq://queue/products"
        };
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        var cancellationToken = TestContext.Current.CancellationToken;

        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await fixture.CritterWatch.GetAsync("/api/critterwatch/services", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                using var document = await JsonDocument.ParseAsync(
                    await response.Content.ReadAsStreamAsync(cancellationToken),
                    cancellationToken: cancellationToken);
                var responseStrings = EnumerateStrings(document.RootElement).ToArray();
                var registered = responseStrings
                    .Where(value => expectedServices.Contains(value, StringComparer.Ordinal))
                    .Distinct(StringComparer.Ordinal)
                    .ToHashSet(StringComparer.Ordinal);
                if (expectedServices.All(registered.Contains))
                {
                    Assert.Equal(expectedServices.Length, registered.Count);
                    var state = document.RootElement.GetRawText();
                    Assert.All(expectedControlQueues, queue => Assert.Contains(queue, state, StringComparison.Ordinal));
                    await AssertTelemetryQueuesAsync(cancellationToken);
                    await AssertConsoleEventStoreAsync(cancellationToken);
                    return;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }

        Assert.Fail("CritterWatch did not persist telemetry registrations for all five monitored services.");
    }

    private async Task AssertTelemetryQueuesAsync(CancellationToken cancellationToken)
    {
        using var management = fixture.Application.CreateHttpClient("rabbitmq", "management");
        var rabbitConnection = new Uri(await fixture.GetConnectionStringAsync("rabbitmq")
            ?? throw new InvalidOperationException("Missing Rabbit connection."));
        var credentials = Uri.UnescapeDataString(rabbitConnection.UserInfo);
        management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));

        foreach (var queue in new[] { "critterwatch", "accounts", "accruals", "finance", "party", "products" })
        {
            using var response = await management.GetAsync($"/api/queues/%2F/{queue}", cancellationToken);
            response.EnsureSuccessStatusCode();
            using var details = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            if (queue == "critterwatch")
            {
                var consumers = details.RootElement.GetProperty("consumer_details").GetArrayLength();
                Assert.True(consumers > 0, "The shared CritterWatch telemetry queue has no console listener.");
            }

            var hasDeadLetterExchange = details.RootElement.TryGetProperty("arguments", out var arguments)
                && arguments.ValueKind == JsonValueKind.Object
                && arguments.TryGetProperty("x-dead-letter-exchange", out _);
            Assert.False(hasDeadLetterExchange, $"Queue {queue} unexpectedly declares native dead-lettering.");
        }
    }

    private async Task AssertConsoleEventStoreAsync(CancellationToken cancellationToken)
    {
        var connectionString = await fixture.GetConnectionStringAsync("critterwatch")
            ?? throw new InvalidOperationException("Missing CritterWatch database connection.");
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var tableCommand = dataSource.CreateCommand("""
            select current_database(), schemaname
            from pg_tables
            where tablename = 'mt_events'
            order by schemaname
            limit 1
            """);
        await using var tableReader = await tableCommand.ExecuteReaderAsync(cancellationToken);
        Assert.True(await tableReader.ReadAsync(cancellationToken));
        Assert.Equal("critterwatch", tableReader.GetString(0));
        var schemaName = tableReader.GetString(1);
        await tableReader.CloseAsync();

        var quotedSchema = new NpgsqlCommandBuilder().QuoteIdentifier(schemaName);
        await using var eventCountCommand = dataSource.CreateCommand($"select count(*) from {quotedSchema}.mt_events");
        var eventCount = (long)(await eventCountCommand.ExecuteScalarAsync(cancellationToken))!;
        Assert.True(eventCount > 0, "CritterWatch did not persist any telemetry events.");
    }

    private static IEnumerable<string> EnumerateStrings(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            if (element.GetString() is { } value)
            {
                yield return value;
            }

            yield break;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                foreach (var value in EnumerateStrings(item))
                {
                    yield return value;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                foreach (var value in EnumerateStrings(property.Value))
                {
                    yield return value;
                }
            }
        }
    }
}
