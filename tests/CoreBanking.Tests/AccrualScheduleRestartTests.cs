using System.Threading.Channels;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;
using Wolverine.Persistence.Durability;
using Wolverine.Postgresql;
using Wolverine.Runtime.Recurring;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed class AccrualScheduleRestartTests(AspireFixture fixture)
{
    private const string ScheduleName = "e5-restart-probe";
    private const string CronExpression = "*/2 * * * *";

    [Fact]
    public async Task Pending_durable_occurrence_survives_host_restart_and_executes_once()
    {
        var connectionString = await fixture.GetConnectionStringAsync("accruals-master");
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        var schema = $"e5_restart_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString!);
        await using (var connection = await admin.OpenConnectionAsync(TestContext.Current.CancellationToken))
        await using (var command = new NpgsqlCommand(
                         $"create schema \"{schema}\"; create table \"{schema}\".schedule_effects (occurrence timestamptz primary key, deliveries integer not null);",
                         connection))
        {
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var handled = new ScheduleOccurrenceSignal();
        IHost? firstHost = null;
        IHost? secondHost = null;
        try
        {
            firstHost = BuildHost(connectionString!, schema, handled);
            await firstHost.StartAsync(TestContext.Current.CancellationToken);

            var firstControl = firstHost.Services.GetRequiredService<IRecurringScheduleControl>();
            var pending = await WaitForPendingScheduleAsync(firstControl);
            while (pending.NextOccurrence is null ||
                   pending.NextOccurrence <= DateTimeOffset.UtcNow.AddSeconds(20))
            {
                Assert.NotNull(pending.NextOccurrence);
                var previousOccurrence = pending.NextOccurrence!.Value;
                Assert.Equal(previousOccurrence, await handled.ReadAsync(TestContext.Current.CancellationToken));
                pending = await WaitForPendingScheduleAsync(firstControl);
            }

            var expectedOccurrence = pending.NextOccurrence!.Value;
            var expectedEnvelopeIds = pending.EnvelopeIds.ToArray();
            var expectedDeduplicationId = pending.DeduplicationId;
            Assert.NotEmpty(expectedEnvelopeIds);

            await firstHost.StopAsync(TestContext.Current.CancellationToken);
            firstHost.Dispose();
            firstHost = null;
            Assert.Null(await ReadEffectDeliveriesAsync(admin, schema, expectedOccurrence));

            secondHost = BuildHost(connectionString!, schema, handled);
            await secondHost.StartAsync(TestContext.Current.CancellationToken);

            var secondControl = secondHost.Services.GetRequiredService<IRecurringScheduleControl>();
            var recovered = await WaitForPendingScheduleAsync(secondControl);
            Assert.Equal(expectedOccurrence, recovered.NextOccurrence);
            Assert.Equal(expectedDeduplicationId, recovered.DeduplicationId);
            Assert.Equal(expectedEnvelopeIds, recovered.EnvelopeIds);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            DateTimeOffset received;
            do
            {
                received = await handled.ReadAsync(timeout.Token);
            } while (received != expectedOccurrence);

            Assert.Equal(1, await ReadEffectDeliveriesAsync(admin, schema, expectedOccurrence));
        }
        finally
        {
            if (firstHost is not null)
            {
                await firstHost.StopAsync(CancellationToken.None);
                firstHost.Dispose();
            }

            if (secondHost is not null)
            {
                await secondHost.StopAsync(CancellationToken.None);
                secondHost.Dispose();
            }

            await using var connection = await admin.OpenConnectionAsync(CancellationToken.None);
            await using var cleanup = new NpgsqlCommand($"drop schema if exists \"{schema}\" cascade", connection);
            await cleanup.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static IHost BuildHost(string connectionString, string schema, ScheduleOccurrenceSignal handled)
    {
        return Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton(handled);
                services.AddSingleton(new ScheduleOccurrenceTable(schema));
                services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
            })
            .UseWolverine(options =>
            {
                options.ServiceName = "CoreBanking.Tests.AccrualScheduleRestart";
                options.Durability.Mode = DurabilityMode.Balanced;
                options.Policies.UseDurableLocalQueues();
                options.PersistMessagesWithPostgresql(connectionString, schema);
                options.Discovery.IncludeType<ScheduleOccurrenceHandler>();
                options.Schedules.ScheduleRecurring<ScheduleOccurrence>(
                        ScheduleName, CronExpression, occurrence => new ScheduleOccurrence(occurrence), TimeZoneInfo.Utc)
                    .UseScheduledMessages();
            })
            .Build();
    }

    private static async Task<RecurringMessageRecord> WaitForPendingScheduleAsync(IRecurringScheduleControl control)
    {
        RecurringMessageRecord? pending = null;
        await DurabilityProbe.UntilAsync(async () =>
        {
            var schedules = await control.QueryAsync(TestContext.Current.CancellationToken);
            pending = schedules.SingleOrDefault(schedule => schedule.Name == ScheduleName);
            return pending?.NextOccurrence is not null && pending.EnvelopeIds.Any();
        }, "A durable recurring schedule occurrence to be recorded");
        return pending!;
    }

    private static async Task<int?> ReadEffectDeliveriesAsync(
        NpgsqlDataSource dataSource, string schema, DateTimeOffset occurrence)
    {
        await using var connection = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"select deliveries from \"{schema}\".schedule_effects where occurrence = @occurrence", connection);
        command.Parameters.AddWithValue("occurrence", occurrence.ToUniversalTime());
        var result = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return result is null ? null : Convert.ToInt32(result);
    }
}

public sealed record ScheduleOccurrence(DateTimeOffset Occurrence);

public sealed class ScheduleOccurrenceSignal
{
    private readonly Channel<DateTimeOffset> _handled = Channel.CreateUnbounded<DateTimeOffset>();

    public ValueTask<DateTimeOffset> ReadAsync(CancellationToken cancellationToken) =>
        _handled.Reader.ReadAsync(cancellationToken);

    public async Task MarkHandledAsync(DateTimeOffset occurrence, CancellationToken cancellationToken)
    {
        await _handled.Writer.WriteAsync(occurrence, cancellationToken);
    }
}

public sealed record ScheduleOccurrenceTable(string Schema);

public sealed class ScheduleOccurrenceHandler
{
    public static async Task Handle(
        ScheduleOccurrence message,
        NpgsqlDataSource dataSource,
        ScheduleOccurrenceTable table,
        ScheduleOccurrenceSignal signal,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"""
            insert into "{table.Schema}".schedule_effects as current (occurrence, deliveries)
            values (@occurrence, 1)
            on conflict (occurrence) do update set deliveries = current.deliveries + 1
            """,
            connection);
        command.Parameters.AddWithValue("occurrence", message.Occurrence.ToUniversalTime());
        await command.ExecuteNonQueryAsync(cancellationToken);
        await signal.MarkHandledAsync(message.Occurrence, cancellationToken);
    }
}
