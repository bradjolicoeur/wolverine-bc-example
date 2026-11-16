using System.Text.Json;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Persistence;
using CoreBanking.ServiceDefaults;
using JasperFx.Events;
using JasperFx.Events.Daemon;
using JasperFx.Resources;
using Marten;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.Marten;
using Wolverine.Persistence.Durability;
using Wolverine.Tracking;
using Marten.Exceptions;
using Wolverine.Persistence.Durability.DeadLetterManagement;
using Xunit;

namespace CoreBanking.Tests;

[Collection(AspireCollection.Name)]
public sealed partial class FinanceJournalRecoveryTests(AspireFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PostingPipelineRejectsAnUnbalancedJournalWithoutPersistingAnySideEffects()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture);
        var sourceId = Guid.NewGuid();
        var accepted = Journal(sourceId, 100m, -100m);
        await harness.Bus.InvokeAsync(
            new JournalPostingProbe("demobank", accepted), new DeliveryOptions { TenantId = "demobank" }, Cancellation);

        var invalidId = Guid.NewGuid();
        var invalid = Journal(invalidId, 100m, -99m);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Bus.InvokeAsync(
                new JournalPostingProbe("demobank", invalid), new DeliveryOptions { TenantId = "demobank" }, Cancellation));
        Assert.Contains("balanced to zero", exception.Message, StringComparison.Ordinal);

        await harness.WaitForFreshTrialBalanceAsync("demobank");
        var acceptedEvents = await harness.JournalEventsForAsync("demobank", sourceId);
        var rejectedEvents = await harness.JournalEventsForAsync("demobank", invalidId);
        Assert.Single(acceptedEvents);
        Assert.Empty(rejectedEvents);
        Assert.Equal(sourceId, acceptedEvents.Single().Data.SourceEventId);

        var balance = await harness.LoadTrialBalanceAsync("demobank");
        Assert.Equal(100m, balance.Balances["USD"]["synthetic-cash"]);
        Assert.Equal(-100m, balance.Balances["USD"]["deposit-liability"]);
        Assert.Equal(acceptedEvents.Single().Sequence, balance.ProjectionPosition);
        Assert.Null(await harness.LoadStatementAsync("demobank", invalidId));
    }

    [Fact]
    public async Task RebuildingFinanceProjectionsRecoversEachTenantFromImmutableEvents()
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture);
        var demoSourceId = Guid.NewGuid();
        var harborSourceId = Guid.NewGuid();
        await harness.Bus.InvokeAsync(
            new JournalPostingProbe("demobank", Journal(demoSourceId, 125m, -125m)),
            new DeliveryOptions { TenantId = "demobank" }, Cancellation);
        await harness.Bus.InvokeAsync(
            new JournalPostingProbe("harborcu", Journal(harborSourceId, 75m, -75m, "CAD")),
            new DeliveryOptions { TenantId = "harborcu" }, Cancellation);

        var demoStatementId = Guid.NewGuid();
        var harborStatementId = Guid.NewGuid();
        var demoRevision = Revision("demobank", demoStatementId, demoSourceId, 125m);
        var harborRevision = Revision("harborcu", harborStatementId, harborSourceId, 75m, "CAD");
        await harness.AppendStatementAsync("demobank", demoStatementId, demoRevision,
            demoRevision with { Revision = 2, ReplacesRevision = 1, CorrectionReason = "recovered revision" });
        await harness.AppendStatementAsync("harborcu", harborStatementId, harborRevision,
            harborRevision with { Revision = 2, ReplacesRevision = 1, CorrectionReason = "recovered revision" });

        await harness.WaitForFreshTrialBalanceAsync("demobank");
        await harness.WaitForFreshTrialBalanceAsync("harborcu");
        var before = new Dictionary<string, ProjectionSnapshot>(StringComparer.Ordinal)
        {
            ["demobank"] = await harness.SnapshotAsync("demobank", demoStatementId, demoSourceId),
            ["harborcu"] = await harness.SnapshotAsync("harborcu", harborStatementId, harborSourceId)
        };
        AssertSnapshot(before["demobank"], "demobank", "USD", 125m, demoSourceId, demoRevision);
        AssertSnapshot(before["harborcu"], "harborcu", "CAD", 75m, harborSourceId, harborRevision);

        foreach (var tenant in new[] { "demobank", "harborcu" })
        {
            await harness.RebuildProjectionAsync(tenant, nameof(TrialBalanceReadModel));
            await harness.RebuildProjectionAsync(tenant, nameof(StatementReadModel));
        }

        var demoAfter = await harness.SnapshotAsync("demobank", demoStatementId, demoSourceId);
        var harborAfter = await harness.SnapshotAsync("harborcu", harborStatementId, harborSourceId);
        AssertSnapshot(demoAfter, "demobank", "USD", 125m, demoSourceId, demoRevision);
        AssertSnapshot(harborAfter, "harborcu", "CAD", 75m, harborSourceId, harborRevision);
        Assert.Equal(before["demobank"].TrialBalance.Balances, demoAfter.TrialBalance.Balances);
        Assert.Equal(JsonSerializer.Serialize(before["demobank"].Statement.Revisions),
            JsonSerializer.Serialize(demoAfter.Statement.Revisions));
        Assert.Equal(before["demobank"].TrialBalance.ProjectionPosition, demoAfter.TrialBalance.ProjectionPosition);
        Assert.Equal(before["demobank"].Statement.ProjectionPosition, demoAfter.Statement.ProjectionPosition);
        Assert.Equal(before["harborcu"].TrialBalance.Balances, harborAfter.TrialBalance.Balances);
        Assert.Equal(JsonSerializer.Serialize(before["harborcu"].Statement.Revisions),
            JsonSerializer.Serialize(harborAfter.Statement.Revisions));
        Assert.Equal(before["harborcu"].TrialBalance.ProjectionPosition, harborAfter.TrialBalance.ProjectionPosition);
        Assert.Equal(before["harborcu"].Statement.ProjectionPosition, harborAfter.Statement.ProjectionPosition);
        Assert.Equal(demoSourceId,
            Assert.Single(await harness.JournalEventsForAsync("demobank", demoSourceId)).Data.SourceEventId);
        Assert.Equal(harborSourceId,
            Assert.Single(await harness.JournalEventsForAsync("harborcu", harborSourceId)).Data.SourceEventId);
        Assert.Equal(2, (await harness.StreamEventsForAsync("demobank", demoStatementId)).Length);
        Assert.Equal(2, (await harness.StreamEventsForAsync("harborcu", harborStatementId)).Length);

        var demoBalance = await harness.LoadTrialBalanceAsync("demobank");
        var harborBalance = await harness.LoadTrialBalanceAsync("harborcu");
        Assert.Equal(new[] { "USD" }, demoBalance.Balances.Keys);
        Assert.Equal(new[] { "CAD" }, harborBalance.Balances.Keys);
        await harness.AssertProjectionWatermarksAsync("demobank", demoBalance, demoAfter.Statement);
        await harness.AssertProjectionWatermarksAsync("harborcu", harborBalance, harborAfter.Statement);
    }

    private static GLJournalPosted Journal(Guid sourceId, decimal cash, decimal liability, string currency = "USD") =>
        new(sourceId, currency,
            [new GLJournalLine("synthetic-cash", cash), new GLJournalLine("deposit-liability", liability)],
            DateTimeOffset.UtcNow, SourceEventId: sourceId);

    private static StatementRevisionIssuedEvent Revision(
        string tenant, Guid statementId, Guid sourceId, decimal amount, string currency = "USD") =>
        new(tenant, statementId, Guid.NewGuid(), Guid.NewGuid(), 1, currency,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), 1, null, null,
            DateTimeOffset.UtcNow, 2, 2,
            [new StatementJournalLine(sourceId, sourceId, new DateOnly(2026, 1, 31),
                currency, "synthetic-cash", amount)]);

    private static void AssertSnapshot(
        ProjectionSnapshot snapshot, string tenant, string currency, decimal amount,
        Guid sourceId, StatementRevisionIssuedEvent firstRevision)
    {
        Assert.Equal(tenant, snapshot.Statement.TenantId);
        Assert.Equal(2, snapshot.Statement.CurrentRevision);
        Assert.Equal(2, snapshot.Statement.Revisions.Count);
        Assert.Equal(sourceId, Assert.Single(snapshot.Statement.Revisions[0].Lines).SourceEventId);
        Assert.Equal("recovered revision", snapshot.Statement.Revisions[1].CorrectionReason);
        Assert.Equal(amount, snapshot.TrialBalance.Balances[currency]["synthetic-cash"]);
        Assert.Equal(-amount, snapshot.TrialBalance.Balances[currency]["deposit-liability"]);
        Assert.Equal(firstRevision.Lines[0].SourceEventId, snapshot.Statement.Revisions[0].Lines[0].SourceEventId);
        Assert.Equal(snapshot.TrialBalanceSequence, snapshot.TrialBalance.ProjectionPosition);
        Assert.Equal(snapshot.StatementSequence, snapshot.Statement.ProjectionPosition);
    }

    public sealed record JournalPostingProbe(string TenantId, GLJournalPosted Posted);

    public sealed class JournalPostingProbeHandler
    {
        public static Task<IStartStream> Handle(
            JournalPostingProbe message, IDocumentSession session, CancellationToken cancellationToken) =>
            GLJournalPosting.StartStreamAsync(message.Posted, session, cancellationToken);
    }

    private sealed class FinanceTestHarness : IAsyncDisposable
    {
        private readonly IHost _host;
        private readonly IDocumentStore _store;
        private readonly string _schema;
        private readonly IReadOnlyDictionary<string, string> _connectionStrings;

        public IMessageBus Bus => _host.Services.GetRequiredService<IMessageBus>();
        public IDocumentStore Store => _store;
        public IProjectionCoordinator Coordinator => _host.Services.GetRequiredService<IProjectionCoordinator>();
        public string Schema => _schema;
        public ValueTask<IProjectionDaemon> DaemonAsync(string tenant) =>
            _host.Services.GetRequiredService<IProjectionCoordinator>().DaemonForDatabase(tenant);

        public Task<ITrackedSession> SendAccountOpenedAsync(
            AccountOpened message, string correlationId, bool expectFailure = false)
        {
            var bank = BankTenantRegistry.DevelopmentBanks.Single(tenant => tenant.TenantId == message.TenantId);
            var options = new DeliveryOptions
            {
                TenantId = message.TenantId,
                CorrelationId = correlationId
            }
                .WithHeader("tenant_id", message.TenantId)
                .WithHeader("issuer", bank.Issuer)
                .WithHeader("actor", "teller1")
                .WithHeader("actor_id", "synthetic-subject")
                .WithHeader("actor_kind", "human")
                .WithHeader("authenticated_service_id", "accounts-service")
                .WithHeader("publisher", "CoreBanking.Accounts.Api")
                .WithHeader("source_event_id", message.AccountId.ToString("D"));

            var tracking = _host.TrackActivity().Timeout(TimeSpan.FromSeconds(30));
            if (expectFailure) tracking = tracking.DoNotAssertOnExceptionsDetected();
            return tracking.ExecuteAndWaitAsync(context =>
                {
                    context.UserName = "teller1";
                    context.CorrelationId = correlationId;
                    return context.SendAsync(message, options);
                });
        }

        public Task<ITrackedSession> SendAccountTransactionAsync(
            AccountTransactionPostedV1 message, string correlationId, bool expectFailure = false)
        {
            var bank = BankTenantRegistry.DevelopmentBanks.Single(tenant => tenant.TenantId == message.TenantId);
            var options = new DeliveryOptions
            {
                TenantId = message.TenantId,
                CorrelationId = correlationId
            }
                .WithHeader("tenant_id", message.TenantId)
                .WithHeader("issuer", bank.Issuer)
                .WithHeader("actor", "teller1")
                .WithHeader("actor_id", "synthetic-subject")
                .WithHeader("actor_kind", "human")
                .WithHeader("authenticated_service_id", "accounts-service")
                .WithHeader("publisher", "CoreBanking.Accounts.Api")
                .WithHeader("source_event_id", message.SourceEventId.ToString("D"));

            var tracking = _host.TrackActivity().Timeout(TimeSpan.FromSeconds(30));
            if (expectFailure) tracking = tracking.DoNotAssertOnExceptionsDetected();
            return tracking.ExecuteAndWaitAsync(context =>
                {
                    context.UserName = "teller1";
                    context.CorrelationId = correlationId;
                    return context.SendAsync(message, options);
                });
        }

        public async Task<string?> DeadLetterExceptionTypeAsync(string tenant, Guid envelopeId)
        {
            await using var connection = new NpgsqlConnection(_connectionStrings[$"finance-{tenant}"]);
            await connection.OpenAsync(Cancellation);
            await using var command = new NpgsqlCommand(
                $"select exception_type from \"{_schema}\".wolverine_dead_letters where id = @id", connection);
            command.Parameters.AddWithValue("id", envelopeId);
            return await command.ExecuteScalarAsync(Cancellation) as string;
        }

        private async Task<IMessageStore> MessageStoreForAsync(string tenant) =>
            Assert.Single(await _host.Services.GetRequiredService<Wolverine.Runtime.IWolverineRuntime>()
                .Stores.FindForTenantAsync(tenant));

        public async Task<DeadLetterEnvelope?> DeadLetterForAsync(string tenant, Guid envelopeId) =>
            await (await MessageStoreForAsync(tenant)).DeadLetters
                .DeadLetterEnvelopeByIdAsync(envelopeId, tenant);

        public async Task ReplayDeadLetterAsync(string tenant, Guid envelopeId) =>
            await (await MessageStoreForAsync(tenant)).DeadLetters.ReplayAsync(
                new DeadLetterEnvelopeQuery { MessageIds = [envelopeId] }, Cancellation);

        public Task<ITrackedSession> ReplayAccountOpenedAndWaitAsync(string tenant, Guid envelopeId) =>
            _host.TrackActivity()
                .WaitForExecutionOf<AccountOpened>(1)
                .Timeout(TimeSpan.FromSeconds(30))
                .ExecuteAndWaitAsync(_ => ReplayDeadLetterAsync(tenant, envelopeId));

        public Task WaitForHandledAsync(string tenant, Guid envelopeId) =>
            DurabilityProbe.UntilAsync(async () =>
            {
                await using var connection = new NpgsqlConnection(_connectionStrings[$"finance-{tenant}"]);
                await connection.OpenAsync(Cancellation);
                await using var command = new NpgsqlCommand(
                    $"select status from \"{_schema}\".wolverine_incoming_envelopes where id = @id", connection);
                command.Parameters.AddWithValue("id", envelopeId);
                return (await command.ExecuteScalarAsync(Cancellation)) as string == "Handled";
            }, $"Finance durable inbox acknowledgement for envelope {envelopeId}");

        private FinanceTestHarness(
            IHost host, string schema, IReadOnlyDictionary<string, string> connectionStrings)
        {
            _host = host;
            _store = host.Services.GetRequiredService<IDocumentStore>();
            _schema = schema;
            _connectionStrings = connectionStrings;
        }

        public static async Task<FinanceTestHarness> StartAsync(
            AspireFixture fixture, bool accountOpenedScenario = false)
        {
            var schema = $"e6_s1_{Guid.NewGuid():N}";
            var connectionStrings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["finance-demobank"] = await RequiredConnectionAsync(fixture, "finance-demobank"),
                ["finance-harborcu"] = await RequiredConnectionAsync(fixture, "finance-harborcu"),
                ["finance-master"] = await RequiredConnectionAsync(fixture, "finance-master")
            };
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(connectionStrings.Select(pair =>
                    new KeyValuePair<string, string?>($"ConnectionStrings:{pair.Key}", pair.Value)))
                .Build();
            var tenants = new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks);
            var databases = new TenantDatabaseRegistry(configuration, tenants, BankContext.Finance);
            var host = Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton(tenants);
                    services.AddSingleton(databases);
                    services.AddSingleton(TimeProvider.System);
                    services.AddMarten(options =>
                    {
                        options.DatabaseSchemaName = schema;
                        MartenConfiguration.Configure(options, databases);
                    })
                    .ApplyAllDatabaseChangesOnStartup()
                    .AddAsyncDaemon(DaemonMode.Solo)
                    .IntegrateWithWolverine(options =>
                    {
                        options.MainDatabaseConnectionString = connectionStrings["finance-master"];
                        options.MessageStorageSchemaName = schema;
                        options.TransportSchemaName = schema;
                    });
                    services.AddResourceSetupOnStartup();
                })
                .UseWolverine(options =>
                {
                    options.ServiceName = accountOpenedScenario
                        ? "CoreBanking.Accounts.Api"
                        : "CoreBanking.Finance.Service";
                    options.Durability.Mode = DurabilityMode.Balanced;
                    options.Policies.AutoApplyTransactions();
                    options.Policies.OnException<ConcurrentUpdateException>()
                        .RetryWithCooldown(
                            TimeSpan.FromMilliseconds(50),
                            TimeSpan.FromMilliseconds(200),
                            TimeSpan.FromMilliseconds(500))
                        .Then.MoveToErrorQueue();
                    options.Policies.OnException<SourceEventConflictException>().MoveToErrorQueue();
                    if (accountOpenedScenario)
                    {
                        // Simulate Accounts after trusted ingress; the Finance handler and store remain production code.
                        options.EnableRelayOfUserName = true;
                        options.Policies.UseDurableLocalQueues();
                        options.Discovery.IncludeType(typeof(AccountOpenedHandler));
                        options.Discovery.IncludeType(typeof(AccountTransactionPostedHandler));
                    }
                    options.Discovery.IncludeType<JournalPostingProbeHandler>();
                    options.Discovery.IncludeType(typeof(IssueStatementHandler));
                    options.Discovery.IncludeType(typeof(ReissueStatementHandler));
                })
                .Build();

            try
            {
                await host.StartAsync(Cancellation);
                return new FinanceTestHarness(host, schema, connectionStrings);
            }
            catch
            {
                host.Dispose();
                await DropSchemasAsync(schema, connectionStrings);
                throw;
            }
        }

        public async Task<IEvent<GLJournalPosted>[]> JournalEventsForAsync(string tenant, Guid streamId)
        {
            await using var session = _store.QuerySession(tenant);
            return (await session.Events.FetchStreamAsync(streamId, token: Cancellation))
                .OfType<IEvent<GLJournalPosted>>().ToArray();
        }

        public async Task<TrialBalanceReadModel> LoadTrialBalanceAsync(string tenant)
        {
            await using var session = _store.QuerySession(tenant);
            return (await session.LoadAsync<TrialBalanceReadModel>(
                TrialBalanceReadModel.ProjectionId, Cancellation))!;
        }

        public async Task<StatementReadModel?> LoadStatementAsync(string tenant, Guid statementId)
        {
            await using var session = _store.QuerySession(tenant);
            return await session.LoadAsync<StatementReadModel>(statementId, Cancellation);
        }

        public async Task<IEvent[]> StreamEventsForAsync(string tenant, Guid streamId)
        {
            await using var session = _store.QuerySession(tenant);
            return (await session.Events.FetchStreamAsync(streamId, token: Cancellation)).ToArray();
        }

        public async Task AppendStatementAsync(
            string tenant, Guid statementId, params StatementRevisionIssuedEvent[] revisions)
        {
            await using var session = _store.LightweightSession(tenant);
            session.Events.StartStream(statementId, revisions);
            await session.SaveChangesAsync(Cancellation);
        }

        public async Task RebuildProjectionAsync(string tenant, string projectionName)
        {
            var daemon = await _store.BuildProjectionDaemonAsync(tenant);
            await daemon.RebuildProjectionAsync(projectionName, TimeSpan.FromMinutes(1), Cancellation);
        }

        public async Task WaitForFreshTrialBalanceAsync(string tenant)
        {
            await DurabilityProbe.UntilAsync(async () =>
            {
                var balance = await LoadTrialBalanceAsync(tenant);
                if (balance is null) return false;
                var statistics = await _store.Advanced.FetchEventStoreStatistics(tenant, Cancellation);
                var progress = await _store.Advanced.AllProjectionProgress(tenant, Cancellation);
                var trialProgress = progress.FirstOrDefault(row =>
                    row.ShardName.StartsWith(nameof(TrialBalanceReadModel) + ":", StringComparison.Ordinal));
                return trialProgress is not null &&
                       trialProgress.Sequence >= statistics.EventSequenceNumber;
            }, $"Finance trial-balance projection to catch up for {tenant}");
        }

        public async Task<ProjectionSnapshot> SnapshotAsync(string tenant, Guid statementId, Guid journalSourceId)
        {
            await WaitForFreshTrialBalanceAsync(tenant);
            var balance = await LoadTrialBalanceAsync(tenant);
            var statement = (await LoadStatementAsync(tenant, statementId))!;
            var journalEvents = await JournalEventsForAsync(tenant, journalSourceId);
            var statementEvents = await StreamEventsForAsync(tenant, statementId);
            return new ProjectionSnapshot(
                balance, statement, journalEvents.Last().Sequence, statementEvents.Last().Sequence);
        }

        public async Task AssertProjectionWatermarksAsync(
            string tenant, TrialBalanceReadModel balance, StatementReadModel statement)
        {
            var progress = await _store.Advanced.AllProjectionProgress(tenant, Cancellation);
            var trialProgress = Assert.Single(progress, row =>
                row.ShardName.StartsWith(nameof(TrialBalanceReadModel) + ":", StringComparison.Ordinal));
            var statementProgress = Assert.Single(progress, row =>
                row.ShardName.StartsWith(nameof(StatementReadModel) + ":", StringComparison.Ordinal));
            Assert.True(trialProgress.Sequence >= balance.ProjectionPosition);
            Assert.True(statementProgress.Sequence >= statement.ProjectionPosition);
            var statistics = await _store.Advanced.FetchEventStoreStatistics(tenant, Cancellation);
            Assert.True(trialProgress.Sequence >= statistics.EventSequenceNumber);
            Assert.True(statementProgress.Sequence >= statistics.EventSequenceNumber);
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync(CancellationToken.None);
            _host.Dispose();
            await DropSchemasAsync(_schema, _connectionStrings);
        }

        private static async Task<string> RequiredConnectionAsync(AspireFixture fixture, string name) =>
            await fixture.GetConnectionStringAsync(name)
            ?? throw new InvalidOperationException($"Aspire did not provide {name}.");

        private static async Task DropSchemasAsync(
            string schema, IReadOnlyDictionary<string, string> connectionStrings)
        {
            foreach (var connectionString in connectionStrings.Values.Distinct(StringComparer.Ordinal))
            {
                await using var dataSource = NpgsqlDataSource.Create(connectionString);
                await using var connection = await dataSource.OpenConnectionAsync(CancellationToken.None);
                await using var command = new NpgsqlCommand($"drop schema if exists \"{schema}\" cascade", connection);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
    }

    private sealed record ProjectionSnapshot(
        TrialBalanceReadModel TrialBalance,
        StatementReadModel Statement,
        long TrialBalanceSequence,
        long StatementSequence);
}
