extern alias PartyApi;
extern alias ProductsService;

using Alba;
using System.Security.Cryptography;
using System.Text;
using CoreBanking.ServiceDefaults;
using Marten;
using Npgsql;
using Xunit;
using PartyProgram = PartyApi::Program;
using ProductsProgram = ProductsService::Program;

namespace CoreBanking.Tests;

public sealed class PartyProductProductionHttpFixture(AspireFixture fixture) : IAsyncLifetime
{
    private readonly string _schema = $"e9_party_products_http_{Guid.NewGuid():N}";
    private readonly Dictionary<string, string> _connections = new(StringComparer.Ordinal);
    public IAlbaHost Party { get; private set; } = null!;
    public IAlbaHost Products { get; private set; } = null!;
    public string Schema => _schema;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        try
        {
            Party = await ProductionHttpFixtureSupport.StartAsync<PartyProgram>(
                fixture, "party", _schema, _connections);
            Products = await ProductionHttpFixtureSupport.StartAsync<ProductsProgram>(
                fixture, "products", _schema, _connections);
        }
        catch (Exception exception)
        {
            await DisposeAsync();
            throw new InvalidOperationException(
                $"Production Party/Products Alba initialization failed ({exception.GetType().FullName}).");
        }
    }

    public async Task AssertNoWritesAsync(Func<Task> action)
    {
        var before = await SnapshotAsync();
        await action();
        Assert.Equal(before, await SnapshotAsync());
    }

    private async Task<string[]> SnapshotAsync()
    {
        var snapshot = new List<string>();
        foreach (var (resource, connectionString) in _connections.OrderBy(pair => pair.Key))
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(Cancellation);
            var tables = new List<string>();
            await using (var query = new NpgsqlCommand("""
                select tablename from pg_tables where schemaname = @schema
                and (tablename in ('mt_events', 'mt_streams', 'wolverine_outgoing_envelopes')
                     or starts_with(tablename, 'mt_doc_')) order by tablename
                """, connection))
            {
                query.Parameters.AddWithValue("schema", _schema);
                await using var reader = await query.ExecuteReaderAsync(Cancellation);
                while (await reader.ReadAsync(Cancellation)) tables.Add(reader.GetString(0));
            }
            foreach (var table in tables)
            {
                var quoted = new NpgsqlCommandBuilder().QuoteIdentifier(table);
                await using var rows = new NpgsqlCommand(
                    $"select coalesce(jsonb_agg(body order by body::text), '[]'::jsonb)::text " +
                    $"from (select to_jsonb(t) as body from \"{_schema}\".{quoted} t) s", connection);
                var body = (string)(await rows.ExecuteScalarAsync(Cancellation))!;
                // Digest stable business/event/outbox rows so assertion failures never print envelopes.
                snapshot.Add($"{resource}.{table}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))}");
            }
        }
        return snapshot.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        var failures = new List<string>();
        foreach (var host in new[] { Party, Products })
        {
            if (host is null) continue;
            try
            {
                await host.DisposeAsync();
            }
            catch (Exception exception)
            {
                failures.Add($"host dispose: {exception.GetType().FullName}");
            }
        }

        foreach (var (resource, connectionString) in _connections)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();
                await using var drop = new NpgsqlCommand($"drop schema if exists \"{_schema}\" cascade", connection);
                await drop.ExecuteNonQueryAsync();
                await using var verify = new NpgsqlCommand(
                    "select count(*) from information_schema.schemata where schema_name = @schema", connection);
                verify.Parameters.AddWithValue("schema", _schema);
                Assert.Equal(0L, await verify.ExecuteScalarAsync());
            }
            catch (Exception exception)
            {
                failures.Add($"{resource} schema cleanup: {exception.GetType().FullName}");
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(
                $"Production Party/Products fixture cleanup failed: {string.Join("; ", failures)}.");
    }
}
