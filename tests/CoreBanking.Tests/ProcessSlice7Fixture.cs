extern alias FinanceService;
extern alias AccrualsService;
extern alias AccountsApi;
using Alba;
using CoreBanking.Finance.Service;
using CoreBanking.ServiceDefaults;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using FinanceProgram = FinanceService::Program;
using AccrualsProgram = AccrualsService::Program;
using AccountsProgram = AccountsApi::Program;

namespace CoreBanking.Tests;

public sealed class ProcessSlice7Fixture : IAsyncLifetime
{
    private readonly FinanceSlice5Fixture _database = new();
    public IAlbaHost Finance { get; private set; } = null!;
    public IAlbaHost Accounts { get; private set; } = null!;
    public IAlbaHost Accruals => _database.Accruals;
    public string Schema => _database.Schema;
    public string Connection(string context, string tenant) => _database.Connection($"{context}-{tenant}");

    public async ValueTask InitializeAsync()
    {
        try
        {
            _database.ConfigureFinanceServices = services =>
                services.AddSingleton<IFinanceJobsIdentityProvider, SyntheticFinanceJobsIdentity>();
            await _database.InitializeAsync();
            Finance = _database.Host;
            await using (var connection = new NpgsqlConnection(_database.Connection("postgres")))
            {
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                foreach (var name in new[] { "accounts-master", "accounts-demobank", "accounts-harborcu" })
                {
                    await using var command = new NpgsqlCommand($"create database \"{name}\"", connection);
                    await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                }
            }
            Accounts = await _database.StartHostAsync<AccountsProgram>("accounts");
            foreach (var context in new[] { "finance", "accruals" })
                foreach (var tenant in new[] { "demobank", "harborcu" })
                    await SqlAsync(context, tenant, $"""
                    create table "{Schema}".slice7_publications (id uuid primary key, message_type text, body bytea);
                    create function "{Schema}".slice7_observe() returns trigger language plpgsql as $$
                    begin
                        insert into "{Schema}".slice7_publications values (NEW.id, NEW.message_type, NEW.body)
                            on conflict (id) do nothing;
                        return NEW;
                    end; $$;
                    create trigger slice7_observe after insert on "{Schema}".wolverine_outgoing_envelopes
                        for each row execute function "{Schema}".slice7_observe();
                    create trigger slice7_observe_local after insert on "{Schema}".wolverine_incoming_envelopes
                        for each row execute function "{Schema}".slice7_observe();
                    """);
        }
        catch { await DisposeAsync(); throw; }
    }

    public async Task RestartFinanceAsync()
    {
        await _database.RestartFinanceAsync();
        Finance = _database.Host;
    }

    public Task RestartAccrualsAsync() => _database.RestartAccrualsAsync();

    public Task<IAlbaHost> NonDevelopmentAccrualsAsync(string environment) =>
        _database.StartHostAsync<AccrualsProgram>("accruals", environment, $"slice7_{environment.ToLowerInvariant()}_{Guid.NewGuid():N}");

    public async Task<long> SqlAsync(string context, string tenant, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Connection(context, tenant));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        for (var i = 0; i < parameters.Length; i++) command.Parameters.AddWithValue($"p{i}", parameters[i]);
        var result = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return result is long value ? value : 0;
    }

    public Task<long> PublicationCountAsync(string context, string tenant, string fact,
        string types = "EndOfDayRunRequested|CloseAccountingPeriodV1|IssueStatementV1|StartDailyAccrual|RunPeriodCapitalization")
    {
        var guid = Guid.Parse(fact);
        var network = new byte[16];
        guid.TryWriteBytes(network, bigEndian: true, out _);
        return SqlAsync(context, tenant, $"""
            select count(*) from "{Schema}".slice7_publications
            where message_type ~ @p3
            and (position(@p0 in body) > 0 or position(@p1 in body) > 0 or position(@p2 in body) > 0)
            """, System.Text.Encoding.UTF8.GetBytes(fact), guid.ToByteArray(), network, $"({types})$");
    }

    public async ValueTask DisposeAsync()
    {
        try { if (Accounts is not null) await Accounts.DisposeAsync(); }
        finally { await _database.DisposeAsync(); }
    }

    private sealed class SyntheticFinanceJobsIdentity : IFinanceJobsIdentityProvider
    {
        public Task<FinanceServiceIdentity> AcquireAsync(BankTenant bank, CancellationToken cancellationToken) =>
            Task.FromResult(new FinanceServiceIdentity("finance-jobs", "synthetic-finance-service", bank.Issuer, bank.TenantId));
    }
}
