extern alias AccrualsService;
extern alias FinanceService;

using Alba;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Persistence;
using Marten;
using Npgsql;
using Xunit;
using AccrualsProgram = AccrualsService::Program;
using FinanceProgram = FinanceService::Program;

namespace CoreBanking.Tests;

public sealed class FinanceAccrualsProductionHttpFixture(AspireFixture fixture) : IAsyncLifetime
{
    private readonly string _schema = $"e9_finance_accruals_http_{Guid.NewGuid():N}";
    private readonly Dictionary<string, string> _connections = new(StringComparer.Ordinal);

    public IAlbaHost Finance { get; private set; } = null!;
    public IAlbaHost Accruals { get; private set; } = null!;
    public string Schema => _schema;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static Guid AccountId(string tenant) => SyntheticTestData.IdFor($"e9-production-http/{tenant}/account");
    public static Guid JournalId(string tenant) => SyntheticTestData.IdFor($"e9-production-http/{tenant}/journal");
    public static Guid PeriodId(string tenant) => SyntheticTestData.IdFor($"e9-production-http/{tenant}/period");
    public static Guid StatementId(string tenant) => SyntheticTestData.IdFor($"e9-production-http/{tenant}/statement");
    public static Guid ProductId(string tenant) => SyntheticTestData.IdFor($"e9-production-http/{tenant}/product");
    public static string Currency(string tenant) => tenant == "demobank" ? "USD" : "CAD";
    public static DateOnly PeriodStart => new(2026, 10, 1);
    public static DateOnly PeriodEnd => new(2026, 10, 31);

    public async ValueTask InitializeAsync()
    {
        try
        {
            Finance = await ProductionHttpFixtureSupport.StartAsync<FinanceProgram>(
                fixture, "finance", _schema, _connections);
            Accruals = await ProductionHttpFixtureSupport.StartAsync<AccrualsProgram>(
                fixture, "accruals", _schema, _connections);
            await SeedFinanceReadsAsync();
        }
        catch (Exception exception)
        {
            await DisposeAsync();
            throw new InvalidOperationException(
                $"Production Finance/Accruals Alba initialization failed ({exception.GetType().FullName}).");
        }
    }

    private async Task SeedFinanceReadsAsync()
    {
        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            var accountId = AccountId(tenant);
            var journalId = JournalId(tenant);
            var statementId = StatementId(tenant);
            var currency = Currency(tenant);
            await using var session = Finance.DocumentStore().LightweightSession(tenant);
            session.Events.StartStream<GLJournalTransaction>(journalId, new GLJournalPosted(
                accountId,
                currency,
                [new GLJournalLine("synthetic-cash", 73m), new GLJournalLine("deposit-liability", -73m)],
                SyntheticTestData.EventTime,
                ProductId(tenant),
                1,
                PeriodEnd,
                journalId,
                SourceFactType: "SyntheticProductionHttpSeed"));
            session.Events.StartStream<AccountingPeriod>(PeriodId(tenant), new AccountingPeriodClosedEvent(
                tenant, PeriodId(tenant), PeriodStart, PeriodEnd, SyntheticTestData.EventTime, 1, 1));
            session.Events.StartStream<StatementArtifact>(statementId, new StatementRevisionIssuedEvent(
                tenant, statementId, accountId, ProductId(tenant), 1, currency, PeriodStart, PeriodEnd,
                1, null, null, SyntheticTestData.EventTime, 1, 1,
                [new StatementJournalLine(journalId, null, PeriodEnd, currency, "deposit-liability", -73m)]));
            await session.SaveChangesAsync(Cancellation);
        }

        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                using var session = Finance.DocumentStore().QuerySession(tenant);
                return await session.LoadAsync<TrialBalanceReadModel>(
                           TrialBalanceReadModel.ProjectionId, Cancellation) is not null &&
                       await session.LoadAsync<StatementReadModel>(StatementId(tenant), Cancellation) is not null;
            }, $"Finance trial-balance and statement projections for {tenant}");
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
                snapshot.Add($"{resource}.{table}:{Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body)))}");
            }
        }

        return snapshot.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        var failures = new List<string>();
        foreach (var host in new[] { Finance, Accruals })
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
                $"Production Finance/Accruals fixture cleanup failed: {string.Join("; ", failures)}.");
    }
}
