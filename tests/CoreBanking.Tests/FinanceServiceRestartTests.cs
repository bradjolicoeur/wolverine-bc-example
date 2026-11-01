using System.Diagnostics;
using System.Net;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class FinanceServiceRestartTests(AspireFixture fixture, ITestOutputHelper output)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PendingFinanceInboxSurvivesServiceRestartWithoutDuplicateAccountOrJournal()
    {
        await using var probe = new DurabilityProbe(fixture);
        await probe.StartCaptureAsync();

        var financeConnectionString = await fixture.GetConnectionStringAsync("finance-demobank")
            ?? throw new InvalidOperationException("Missing Finance tenant connection.");
        await using var lockConnection = new NpgsqlConnection(financeConnectionString);
        await lockConnection.OpenAsync(Cancellation);
        await using var transaction = await lockConnection.BeginTransactionAsync(Cancellation);
        await using (var lockCommand = new NpgsqlCommand("lock table mt_events in share mode", lockConnection, transaction))
            await lockCommand.ExecuteNonQueryAsync(Cancellation);
        await using var blockerCommand = new NpgsqlCommand("select pg_backend_pid()", lockConnection, transaction);
        var blockerPid = (int)(await blockerCommand.ExecuteScalarAsync(Cancellation))!;

        var lockReleased = false;
        try
        {
            var token = await DemoIdentity.Load().GetAccessTokenAsync(fixture.Keycloak, "teller1");
            var opened = await probe.OpenAsync(token, null);
            Assert.Equal(HttpStatusCode.Created, opened.Status);
            Assert.NotNull(opened.Id);

            var captured = await probe.CaptureAsync();
            var messageId = Guid.Parse(captured["properties"]!["message_id"]!.GetValue<string>());
            Assert.Equal(opened.Id.Value.ToString(),
                captured["properties"]!["headers"]!["source_event_id"]!.GetValue<string>());

            await DurabilityProbe.UntilAsync(async () =>
                await probe.ScalarAsync("finance-demobank",
                    "select count(*) from wolverine_incoming_envelopes where id = @id and status <> 'Handled'",
                    messageId) is long count && count == 1,
                "The precise Finance envelope to remain durably pending");
            await DurabilityProbe.UntilAsync(
                () => IsBlockedByAsync(financeConnectionString, blockerPid),
                "The Finance handler to wait on the test-owned event-store lock");
            Assert.Equal(0, await probe.CountAsync("finance-demobank", "mt_events", opened.Id.Value));

            var originalProcessId = GetProcessId();
            Assert.NotEqual(Environment.ProcessId, originalProcessId);
            using (var financeProcess = Process.GetProcessById(originalProcessId))
            {
                Assert.False(financeProcess.HasExited);
                // Aspire launches `dotnet run`; killing only that launcher leaves the service alive.
                financeProcess.Kill(entireProcessTree: true);
                await financeProcess.WaitForExitAsync(Cancellation);
            }

            var command = fixture.Application.Services.GetRequiredService<ResourceCommandService>();
            var result = await command.ExecuteCommandAsync(
                "finance-service", KnownResourceCommands.StartCommand, Cancellation);
            Assert.True(result.Success, "Aspire did not report a successful Finance service start.");
            await fixture.Application.ResourceNotifications
                .WaitForResourceAsync("finance-service", KnownResourceStates.Running, Cancellation)
                .WaitAsync(TimeSpan.FromMinutes(2), Cancellation);
            var restartedProcessId = GetProcessId();
            Assert.NotEqual(originalProcessId, restartedProcessId);
            output.WriteLine(
                $"Finance service restarted from PID {originalProcessId} to {restartedProcessId}; pending message {messageId} resumed.");

            Assert.True(string.Equals(financeConnectionString,
                await fixture.GetConnectionStringAsync("finance-demobank"), StringComparison.Ordinal),
                "The Finance service restarted with the same tenant message and event store.");
            Assert.Equal(1L, await probe.ScalarAsync("finance-demobank",
                "select count(*) from wolverine_incoming_envelopes where id = @id and status <> 'Handled'",
                messageId));
            Assert.Equal(0, await probe.CountAsync("finance-demobank", "mt_events", opened.Id.Value));

            await transaction.RollbackAsync(Cancellation);
            lockReleased = true;

            await probe.WaitForHandledAsync(messageId);
            await probe.WaitForJournalAsync("demobank", opened.Id.Value);
            Assert.Equal(1, await probe.CountAsync("accounts-demobank", "mt_streams", opened.Id.Value));
            Assert.Equal(1, await probe.CountAsync("accounts-demobank", "mt_events", opened.Id.Value));
            Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_streams", opened.Id.Value));
            Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_events", opened.Id.Value));

            var replayId = await probe.PublishAsync(captured);
            await probe.WaitForHandledAsync(replayId);
            Assert.Equal(1, await probe.CountAsync("finance-demobank", "mt_events", opened.Id.Value));
            var subsequent = await probe.OpenAsync(token, null);
            Assert.Equal(HttpStatusCode.Created, subsequent.Status);
            Assert.NotNull(subsequent.Id);
            await probe.WaitForJournalAsync("demobank", subsequent.Id.Value);
            output.WriteLine("After restart, duplicate delivery and a subsequent account opening completed normally.");

            await new IdentityProbe(fixture).AssertFinanceHttpRecoveredAsync("demobank");
            output.WriteLine("After restart, Finance health and authenticated trial-balance HTTP recovered with a current projection.");
        }
        finally
        {
            if (!lockReleased)
                await transaction.RollbackAsync(CancellationToken.None);
        }
    }

    private static async Task<bool> IsBlockedByAsync(string connectionString, int blockerPid)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("""
            select exists (
                select 1
                from pg_stat_activity
                where @blocker = any(pg_blocking_pids(pid))
            )
            """, connection);
        command.Parameters.AddWithValue("blocker", blockerPid);
        return (bool)(await command.ExecuteScalarAsync(Cancellation))!;
    }

    private int GetProcessId()
    {
        Assert.True(fixture.Application.ResourceNotifications
            .TryGetCurrentState("finance-service", out var resource));
        Assert.Equal("finance-service", resource.Resource.Name);
        Assert.IsType<ProjectResource>(resource.Resource);
        // Aspire 13.6.1 exposes typed snapshot properties, but no public ProcessId constant.
        var property = Assert.Single(resource.Snapshot.Properties,
            item => item.Name == "executable.pid");
        var processId = Assert.IsType<int>(property.Value);
        Assert.True(processId > 0, "The fixture-owned Finance resource must expose a positive process ID.");
        return processId;
    }
}
