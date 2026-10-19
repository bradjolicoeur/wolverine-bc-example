using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

internal sealed class FinanceStorageFailure(AspireFixture fixture, Guid accountId, int failures) : IAsyncDisposable
{
    private readonly string _name = $"e7_fault_{Guid.NewGuid():N}";

    public async Task InstallAsync()
    {
        // Sequences survive rollback, so failed handler transactions still count as attempts.
        await ExecuteAsync($"""
            create sequence {_name};
            create function {_name}() returns trigger language plpgsql as $body$
            begin
                if nextval('{_name}') <= {failures} then
                    raise exception 'E7 transient storage failure' using errcode = '40001';
                end if;
                return new;
            end;
            $body$;
            create trigger {_name} before insert on mt_events
                for each row when (new.stream_id = '{accountId}'::uuid)
                execute function {_name}();
            """);
    }

    public async Task<long> AttemptsAsync() => (long)(await ExecuteAsync($"select last_value from {_name}"))!;

    public Task RepairAsync() => ExecuteAsync($"drop trigger if exists {_name} on mt_events");

    private async Task<object?> ExecuteAsync(string sql, CancellationToken? cancellation = null)
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync("finance-demobank"));
        await connection.OpenAsync(cancellation ?? TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(cancellation ?? TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync() => await ExecuteAsync($"""
        drop trigger if exists {_name} on mt_events;
        drop function if exists {_name}();
        drop sequence if exists {_name};
        """, CancellationToken.None);
}
