using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;
using AccountsPersistence = CoreBanking.Accounts.Api.Persistence.MartenConfiguration;
using FinancePersistence = CoreBanking.Finance.Service.Persistence.MartenConfiguration;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class TenantSchemaReapplicationTests(AspireFixture fixture)
{
    [Fact]
    public async Task ApplyingProductionBusinessSchemaTwicePreservesBothBanksSchemasAndEvents()
    {
        var banks = new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks);
        var connections = new Dictionary<string, string?>();
        foreach (var bank in banks.All)
        {
            foreach (var resource in new[] { bank.AccountsConnectionName, bank.FinanceConnectionName })
                connections[$"ConnectionStrings:{resource}"] = await fixture.GetConnectionStringAsync(resource)
                    ?? throw new InvalidOperationException($"Missing {resource} database resource.");
            await SeedAccountAndWaitForJournalAsync(bank.TenantId);
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(connections).Build();
        var accounts = new TenantDatabaseRegistry(configuration, banks, BankContext.Accounts);
        var finance = new TenantDatabaseRegistry(configuration, banks, BankContext.Finance);
        var databases = accounts.All.Concat(finance.All).ToArray();
        var before = await SnapshotsAsync(databases);

        using var accountsStore = DocumentStore.For(options => AccountsPersistence.Configure(options, accounts));
        using var financeStore = DocumentStore.For(options => FinancePersistence.Configure(options, finance));
        for (var pass = 0; pass < 2; pass++)
        {
            await accountsStore.Storage.ApplyAllConfiguredChangesToDatabaseAsync();
            await financeStore.Storage.ApplyAllConfiguredChangesToDatabaseAsync();
            Assert.Equal(before, await SnapshotsAsync(databases));
        }
    }

    private async Task SeedAccountAndWaitForJournalAsync(string tenant)
    {
        var token = await DemoIdentity.Load(tenant).GetAccessTokenAsync(fixture.Keycloak,
            tenant == "harborcu" ? "teller2" : "teller1");
        var partyId = Guid.NewGuid();
        var parties = new PartyProbe(fixture);
        await parties.EnsureEligibleAsync(tenant, token, partyId);
        await parties.WaitForAccountEligibilityAsync(tenant, partyId, eligible: true);
        var product = await new ProductProbe(fixture).EnsurePublishedAsync(tenant);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/accounts")
        {
            Content = JsonContent.Create(ProductProbe.AddSelection(PartyProbe.AddPartyId(
                new { openingAmount = 19m, currency = "USD" }, partyId), product))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var opened = await fixture.Accounts.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        using var result = await opened.Content.ReadFromJsonAsync<JsonDocument>(TestContext.Current.CancellationToken);
        var id = result!.RootElement.GetProperty("id").GetGuid();
        var ops = await new IdentityProbe(fixture).TokenAsync(tenant, "ops");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        do
        {
            using var read = new HttpRequestMessage(HttpMethod.Get, $"/diagnostics/tenants/{tenant}/journals/{id}");
            read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ops);
            using var journal = await fixture.Finance.SendAsync(read, TestContext.Current.CancellationToken);
            if (journal.StatusCode == HttpStatusCode.OK)
                return;
            Assert.Equal(HttpStatusCode.NotFound, journal.StatusCode);
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
        while (DateTimeOffset.UtcNow < deadline);
        throw new TimeoutException($"No seeded Finance journal for {tenant} within 30 seconds.");
    }

    private static async Task<string[]> SnapshotsAsync(TenantDatabase[] databases)
    {
        var snapshots = new List<string>();
        foreach (var database in databases)
        {
            await using var connection = new NpgsqlConnection(database.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            // Snapshot business rows and schema definitions, not changing durability/node state.
            await using var command = new NpgsqlCommand("""
                select jsonb_build_object(
                    'events', (select jsonb_agg(to_jsonb(e) order by seq_id) from mt_events e),
                    'streams', (select jsonb_agg(to_jsonb(s) order by id) from mt_streams s),
                    'columns', (select jsonb_agg(to_jsonb(c) order by table_name, ordinal_position)
                        from information_schema.columns c
                        where table_schema = 'public' and table_name like 'mt_%'),
                    'indexes', (select jsonb_agg(to_jsonb(i) order by tablename, indexname)
                        from pg_indexes i where schemaname = 'public' and tablename like 'mt_%')
                )::text
                """, connection);
            snapshots.Add((string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
        }
        return snapshots.ToArray();
    }
}
