using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

internal sealed class FinanceStorageFailure(
    AspireFixture fixture, Guid accountId, int failures, string? schema = null) : IAsyncDisposable
{
    private readonly string _name = $"e7_fault_{Guid.NewGuid():N}";

    public async Task InstallAsync()
    {
        var qualifiedName = schema is null ? _name : $"\"{schema}\".{_name}";
        var eventTable = schema is null ? "mt_events" : $"\"{schema}\".mt_events";
        var sequenceName = schema is null ? _name : $"{schema}.{_name}";

        // Sequences survive rollback, so failed handler transactions still count as attempts.
        await ExecuteAsync($"""
            create sequence {qualifiedName};
            create function {qualifiedName}() returns trigger language plpgsql as $body$
            begin
                if nextval('{sequenceName}') <= {failures} then
                    raise exception 'E7 transient storage failure' using errcode = '40001';
                end if;
                return new;
            end;
            $body$;
            create trigger {_name} before insert on {eventTable}
                for each row when (new.stream_id = '{accountId}'::uuid)
                execute function {qualifiedName}();
            """);
    }

    public async Task<long> AttemptsAsync()
    {
        var sequenceName = schema is null ? _name : $"\"{schema}\".{_name}";
        return (long)(await ExecuteAsync($"select last_value from {sequenceName}"))!;
    }

    public Task RepairAsync()
    {
        var eventTable = schema is null ? "mt_events" : $"\"{schema}\".mt_events";
        return ExecuteAsync($"drop trigger if exists {_name} on {eventTable}");
    }

    private async Task<object?> ExecuteAsync(string sql, CancellationToken? cancellation = null)
    {
        await using var connection = new NpgsqlConnection(await fixture.GetConnectionStringAsync("finance-demobank"));
        await connection.OpenAsync(cancellation ?? TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(cancellation ?? TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        var qualifiedName = schema is null ? _name : $"\"{schema}\".{_name}";
        var eventTable = schema is null ? "mt_events" : $"\"{schema}\".mt_events";
        await ExecuteAsync($"""
            drop trigger if exists {_name} on {eventTable};
            drop function if exists {qualifiedName}();
            drop sequence if exists {qualifiedName};
            """, CancellationToken.None);
    }
}
