extern alias PartyApi;
extern alias ProductsService;

using System.Security.Cryptography;
using System.Text;
using Alba;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wolverine;
using Wolverine.Marten;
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
            Party = await CreateAsync<PartyProgram>("party");
            Products = await CreateAsync<ProductsProgram>("products");
        }
        catch (Exception exception)
        {
            await DisposeAsync();
            throw new InvalidOperationException(
                $"Production Party/Products Alba initialization failed ({exception.GetType().FullName}).");
        }
    }

    private async Task<IAlbaHost> CreateAsync<TProgram>(string context) where TProgram : class
    {
        var configuration = new Dictionary<string, string?>
        {
            ["ServiceProvenance:BrokerUserId"] = $"{context}-service",
            ["ConnectionStrings:rabbitmq"] = await fixture.GetConnectionStringAsync($"rabbitmq-{context}"),
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = ""
        };
        foreach (var suffix in new[] { "master", "demobank", "harborcu" })
        {
            var name = $"{context}-{suffix}";
            var connection = await fixture.GetConnectionStringAsync(name)
                ?? throw new InvalidOperationException("Missing fixture database resource.");
            _connections.Add(name, connection);
            configuration[$"ConnectionStrings:{name}"] = connection;
        }
        for (var index = 0; index < BankTenantRegistry.DevelopmentBanks.Count; index++)
        {
            var bank = BankTenantRegistry.DevelopmentBanks[index];
            configuration[$"BankTenants:{index}:TenantId"] = bank.TenantId;
            configuration[$"BankTenants:{index}:Realm"] = bank.Realm;
            configuration[$"BankTenants:{index}:Issuer"] = bank.Issuer;
            configuration[$"BankTenants:{index}:AccountsConnectionName"] = bank.AccountsConnectionName;
            configuration[$"BankTenants:{index}:FinanceConnectionName"] = bank.FinanceConnectionName;
            configuration[$"BankTenants:{index}:ServiceClientId"] = bank.ServiceClientId;
        }
        return await AlbaHost.For<TProgram>(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                services.ConfigureMarten(options => options.DatabaseSchemaName = _schema);
                services.ConfigureWolverine(options =>
                {
                    options.ApplicationAssembly = typeof(TProgram).Assembly;
                    options.Durability.MessageStorageSchemaName = _schema;
                });
                // Aspire owns production broker consumers; these hosts test local HTTP/persistence only.
                services.DisableAllExternalWolverineTransports();
                services.RunWolverineInSoloMode();
            });
        }, ConfigurationOverride.Create(configuration));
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
        try
        {
            if (Party is not null) await Party.DisposeAsync();
            if (Products is not null) await Products.DisposeAsync();
        }
        finally
        {
            foreach (var connectionString in _connections.Values)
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
        }
    }
}
