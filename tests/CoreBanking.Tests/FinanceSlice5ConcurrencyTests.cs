using Alba;
using System.Data;
using System.Reflection;
using System.Runtime.ExceptionServices;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Persistence;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using Marten;
using Marten.Services;
using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wolverine;
using Xunit;

namespace CoreBanking.Tests;

public sealed class FinanceSlice5ConcurrencyTests(FinanceSlice5Fixture fixture) : IClassFixture<FinanceSlice5Fixture>
{
    private static readonly DateOnly Date = new(2001, 1, 31);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private IDocumentStore Store => fixture.Store;

    [Theory]
    [InlineData("demobank", false)]
    [InlineData("harborcu", false)]
    [InlineData("demobank", true)]
    [InlineData("harborcu", true)]
    public async Task CloseNeverIncludesAnUnprojectedJournalCommittedAfterEvidenceRead(string tenant, bool beforeJournalRead)
    {
        var periodId = await SeedReadyAsync(tenant);
        var before = await Store.Advanced.FetchEventStoreStatistics(tenant, Token);
        var race = new EvidenceRace(periodId, 1, () => CommitJournalAsync(tenant), beforeJournalRead);
        var command = new CloseAccountingPeriodV1(tenant, Guid.NewGuid(), periodId, Date, Date);
        var envelope = new Envelope(command) { TenantId = tenant, Source = "CoreBanking.Finance.Service" };
        foreach (var (key, value) in new[] { ("authenticated_service_id", "finance-service"), ("actor_kind", "human"),
            ("actor", "synthetic-ops"), ("actor_id", "synthetic-ops"), ("issuer", $"http://localhost:18080/realms/{tenant}"),
            ("tenant_id", tenant), ("publisher", envelope.Source) }) envelope.Headers[key] = value;
        var context = DispatchProxy.Create<IMessageContext, CloseContext>();
        ((CloseContext)context).Tenant = tenant;
        var published = ((CloseContext)context).Published;
        using var actualSession = Store.LightweightSession(tenant);
        var session = actualSession;
        var evidenceStore = EvidenceProxy.Wrap(Store, race);
        var tenants = fixture.Host.Services.GetRequiredService<BankTenantRegistry>();
        var operation = await AccountingPeriodCloseHandler.Handle(command, envelope, session, evidenceStore, tenants,
            context, NullLogger<AccountingPeriod>.Instance, TimeProvider.System, Token);
        Assert.NotNull(operation);
        operation.Execute(session);
        await session.SaveChangesAsync(Token);
        using var verify = Store.QuerySession(tenant);
        var period = await verify.Events.AggregateStreamAsync<AccountingPeriod>(periodId, token: Token);
        Assert.True(period!.IsClosed);
        Assert.Equal(before.EventSequenceNumber, period.EventWatermark);
        Assert.True(period.EventWatermark < race.JournalSequence);
        Assert.True(period.TrialBalanceWatermark >= period.EventWatermark);
        var output = Assert.Single(published);
        Assert.Equal(period.EventWatermark, output.EventWatermark);
        Assert.Equal(period.TrialBalanceWatermark, output.TrialBalanceWatermark);
        Assert.True(race.Fired);
        Assert.True(race.JournalSequence > before.EventSequenceNumber);
    }

    [Theory]
    [InlineData("demobank", false)]
    [InlineData("harborcu", false)]
    [InlineData("demobank", true)]
    [InlineData("harborcu", true)]
    public async Task ReadinessUsesTheSameJournalCutoffAsClose(string tenant, bool beforeJournalRead)
    {
        var periodId = await SeedReadyAsync(tenant);
        using var baselineSession = Store.QuerySession(tenant);
        var baseline = await AccountingPeriodEvidence.ReadAsync(baselineSession, Store, periodId, Date, Date, TimeProvider.System, Token);
        Assert.True(baseline.TrialBalanceFresh);
        var race = new EvidenceRace(periodId, 1, () => CommitJournalAsync(tenant), beforeJournalRead);
        using var actualRead = Store.QuerySession(tenant);
        var read = actualRead;
        var evidenceStore = EvidenceProxy.Wrap(Store, race);
        var evidence = await AccountingPeriodEvidence.ReadAsync(read, evidenceStore, periodId, Date, Date, TimeProvider.System, Token);
        Assert.True(race.Fired);
        Assert.True(evidence.TrialBalanceFresh);
        Assert.True(evidence.TrialBalanceBalanced);
        Assert.Empty(evidence.MissingDailyCompletions);
        Assert.Empty(evidence.MissingCapitalizationCurrencies);
        Assert.Equal(baseline.TrialBalanceTargetPosition, evidence.TrialBalanceTargetPosition);
        Assert.True(evidence.TrialBalanceProjectionPosition < race.JournalSequence);
    }

    [Theory]
    [InlineData("demobank", false)]
    [InlineData("harborcu", false)]
    [InlineData("demobank", true)]
    [InlineData("harborcu", true)]
    public async Task ReservedLowerSequenceCommittingAfterCutoffCannotChangeSnapshotEvidence(string tenant, bool close)
    {
        var periodId = await SeedReadyAsync(tenant);
        await using var connection = new NpgsqlConnection(fixture.Connection($"finance-{tenant}"));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        var options = SessionOptions.ForTransaction(transaction);
        options.TenantId = tenant;
        var journalId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        long reserved;
        using (var pending = Store.LightweightSession(options))
        {
            var opening = ((GLJournalPosted)FinanceSlice5BalanceTests.Journal(Guid.NewGuid(), Guid.NewGuid(), Date, 5, 0,
                nameof(CoreBanking.Accounts.Contracts.AccountOpened)).Data) with
                { SourceEventId = journalId, ProductId = productId, ProductVersion = 1 };
            var operation = await GLJournalPosting.StartStreamAsync(opening, pending, Token);
            operation.Execute(pending);
            await pending.SaveChangesAsync(Token);
            reserved = Assert.Single(await pending.Events.FetchStreamAsync(journalId, token: Token)).Sequence;
        }
        // Commit a higher event while the lower journal remains invisible and holds its
        // shared fence. A plain max(seq_id) + snapshot would incorrectly allow close.
        using (var higher = Store.LightweightSession(tenant))
        {
            var otherPeriod = Guid.NewGuid();
            higher.Events.StartStream<AccountingPeriod>(otherPeriod,
                new AccountingPeriodClosedEvent(tenant, otherPeriod, Date, Date, DateTimeOffset.UtcNow, 0, 0));
            await higher.SaveChangesAsync(Token);
        }
        var maximum = (await Store.Advanced.FetchEventStoreStatistics(tenant, Token)).EventSequenceNumber;
        Assert.True(reserved < maximum);
        using var read = Store.QuerySession(tenant);
        var evidence = await AccountingPeriodEvidence.ReadAsync(read, Store, periodId, Date, Date, TimeProvider.System, Token);
        Assert.True(evidence.JournalsInFlight);
        Assert.False(evidence.TrialBalanceFresh);
        Assert.Null(evidence.TrialBalanceBalanced);

        var command = new CloseAccountingPeriodV1(tenant, Guid.NewGuid(), periodId, Date, Date);
        var envelope = CloseEnvelope(command);
        var context = DispatchProxy.Create<IMessageContext, CloseContext>();
        ((CloseContext)context).Tenant = tenant;
        if (close)
        {
            using var write = Store.LightweightSession(tenant);
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AccountingPeriodCloseHandler.Handle(command, envelope, write, Store,
                    fixture.Host.Services.GetRequiredService<BankTenantRegistry>(), context,
                    NullLogger<AccountingPeriod>.Instance, TimeProvider.System, Token));
            Assert.Contains("journals are in flight", refusal.Message);
            Assert.Empty(((CloseContext)context).Published);
            Assert.Null(await read.Events.AggregateStreamAsync<AccountingPeriod>(periodId, token: Token));
        }

        if (!close)
        {
            foreach (var role in new[] { "ops", "auditor" })
            {
                var response = await fixture.Host.Scenario(scenario =>
                {
                    scenario.WithRequestHeader("test-tenant", tenant);
                    scenario.WithRequestHeader("test-role", role);
                    scenario.Get.Url($"/api/finance/periods/{periodId}/readiness?periodStart={Date:yyyy-MM-dd}&periodEnd={Date:yyyy-MM-dd}");
                    scenario.StatusCodeShouldBeOk();
                });
                var body = await response.ReadAsJsonAsync<PeriodReadinessResponse>();
                Assert.True(body!.JournalsInFlight);
                Assert.False(body.TrialBalanceFresh);
                Assert.Null(body.TrialBalanceBalanced);
            }
        }

        await transaction.CommitAsync(Token);
        using var latest = Store.QuerySession(tenant);
        Assert.Equal(reserved, Assert.Single(await latest.Events.FetchStreamAsync(journalId, token: Token)).Sequence);
        var after = await AccountingPeriodEvidence.ReadAsync(latest, Store, periodId, Date, Date, TimeProvider.System, Token);
        Assert.False(after.JournalsInFlight);
        Assert.Equal(maximum, after.EventWatermark);
        Assert.Equal(reserved, after.TrialBalanceTargetPosition);
        var missing = Assert.Single(after.MissingDailyCompletions);
        Assert.Equal(productId, missing.ProductId);
        Assert.False(after.TrialBalanceFresh);

        using (var complete = Store.LightweightSession(tenant))
        {
            complete.Insert(new DailyAccrualCompletionReceipt
            { Id = Guid.NewGuid(), BusinessDate = Date, Currency = "USD", ProductId = productId, ProductVersion = 1 });
            await complete.SaveChangesAsync(Token);
        }
        using (var daemon = await Store.BuildProjectionDaemonAsync(tenant))
            await daemon.RebuildProjectionAsync<TrialBalanceProjection>(Token);
        var ready = await AccountingPeriodEvidence.ReadAsync(latest, Store, periodId, Date, Date, TimeProvider.System, Token);
        Assert.False(ready.JournalsInFlight);
        Assert.Empty(ready.MissingDailyCompletions);
        Assert.True(ready.TrialBalanceFresh);
        Assert.True(ready.TrialBalanceBalanced);
        if (close)
        {
            using var write = Store.LightweightSession(tenant);
            var operation = await AccountingPeriodCloseHandler.Handle(command, envelope, write, Store,
                fixture.Host.Services.GetRequiredService<BankTenantRegistry>(), context,
                NullLogger<AccountingPeriod>.Instance, TimeProvider.System, Token);
            Assert.NotNull(operation);
            operation.Execute(write);
            await write.SaveChangesAsync(Token);
            using var verify = Store.QuerySession(tenant);
            var period = await verify.Events.AggregateStreamAsync<AccountingPeriod>(periodId, token: Token);
            Assert.True(period!.IsClosed);
            Assert.Equal(maximum, period.EventWatermark);
            Assert.True(period.EventWatermark >= reserved);
            Assert.True(period.TrialBalanceWatermark >= reserved);
            var published = Assert.Single(((CloseContext)context).Published);
            Assert.Equal(period.EventWatermark, published.EventWatermark);
            Assert.Equal(period.TrialBalanceWatermark, published.TrialBalanceWatermark);
        }
    }

    [Theory]
    [InlineData("demobank", false)]
    [InlineData("harborcu", false)]
    [InlineData("demobank", true)]
    [InlineData("harborcu", true)]
    public async Task StatementIssueAndReissueRefuseReservedLowerJournalsThenIncludeOpeningAndMovements(
        string tenant, bool reissue)
    {
        var start = new DateOnly(2001, 1, 1);
        var account = Guid.NewGuid(); var product = Guid.NewGuid(); var statementId = Guid.NewGuid();
        await PostStatementJournalAsync(tenant, account, product, start.AddDays(-2), 100, "AccountOpened");
        using (var seed = Store.LightweightSession(tenant))
        {
            var period = Guid.NewGuid();
            seed.Events.StartStream<AccountingPeriod>(period,
                new AccountingPeriodClosedEvent(tenant, period, start, Date, DateTimeOffset.UtcNow, 0, 0));
            await seed.SaveChangesAsync(Token);
        }
        using (var daemon = await Store.BuildProjectionDaemonAsync(tenant))
            await daemon.RebuildProjectionAsync<TrialBalanceProjection>(Token);
        var issue = new IssueStatementV1(tenant, Guid.NewGuid(), statementId, account, product, 1, start, Date);
        var correction = new ReissueStatementV1(tenant, Guid.NewGuid(), statementId, "Reserved journal correction");
        var context = DispatchProxy.Create<IMessageContext, StatementContext>();
        ((StatementContext)context).Tenant = tenant;
        var tenants = fixture.Host.Services.GetRequiredService<BankTenantRegistry>();
        StatementRevisionIssuedEvent? original = null;
        if (reissue)
        {
            using var write = Store.LightweightSession(tenant);
            var operation = await StatementIssuance.IssueAsync(issue, StatementEnvelope(issue, tenant), write,
                Store, tenants, context, TimeProvider.System, Token);
            operation!.Execute(write);
            await write.SaveChangesAsync(Token);
            original = Assert.Single((await write.Events.AggregateStreamAsync<StatementArtifact>(statementId, token: Token))!.Revisions);
            Assert.Equal(new StatementBalanceSnapshot(100, 100), original.Balances);
        }
        ((StatementContext)context).Published.Clear();

        await using var connection = new NpgsqlConnection(fixture.Connection($"finance-{tenant}"));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        var options = SessionOptions.ForTransaction(transaction);
        options.TenantId = tenant;
        var prePeriod = StatementJournal(account, product, start.AddDays(-1), 50);
        var movement = StatementJournal(account, product, start, 25);
        long reserved;
        using (var pending = Store.LightweightSession(options))
        {
            (await GLJournalPosting.StartStreamAsync(prePeriod, pending, Token)).Execute(pending);
            (await GLJournalPosting.StartStreamAsync(movement, pending, Token)).Execute(pending);
            await pending.SaveChangesAsync(Token);
            reserved = Assert.Single(await pending.Events.FetchStreamAsync(prePeriod.SourceEventId, token: Token)).Sequence;
        }
        // A higher journal commits while both lower journal sequences are still reserved.
        // No fabricated progression: in-flight refusal must precede the stale-projection gate.
        var higher = await PostStatementJournalAsync(tenant, account, product, Date, 10);
        Assert.True(higher > reserved);
        using (var visible = Store.QuerySession(tenant))
        {
            Assert.Empty(await visible.Events.FetchStreamAsync(prePeriod.SourceEventId, token: Token));
            Assert.Equal(higher, FinanceEventWatermarks.LatestSequence<GLJournalPosted>(
                await visible.Events.QueryAllRawEvents().ToListAsync(Token)));
        }
        using (var write = Store.LightweightSession(tenant))
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                if (reissue)
                    await StatementIssuance.ReissueAsync(correction, StatementEnvelope(correction, tenant), write,
                        Store, tenants, context, TimeProvider.System, Token);
                else
                    await StatementIssuance.IssueAsync(issue, StatementEnvelope(issue, tenant), write,
                        Store, tenants, context, TimeProvider.System, Token);
            });
            Assert.Contains("journals are in flight", failure.Message);
            Assert.Empty(((StatementContext)context).Published);
        }
        using (var read = Store.QuerySession(tenant))
        {
            var prior = await read.Events.AggregateStreamAsync<StatementArtifact>(statementId, token: Token);
            if (reissue) Assert.Equal(original, Assert.Single(prior!.Revisions));
            else Assert.Null(prior);
        }
        var contendedBalance = await fixture.Host.Scenario(scenario =>
        {
            scenario.WithRequestHeader("test-tenant", tenant);
            scenario.WithRequestHeader("test-role", "ops");
            scenario.Get.Url("/api/finance/trial-balance");
            scenario.StatusCodeShouldBeOk();
        });
        var notReady = await contendedBalance.ReadAsJsonAsync<GetTrialBalanceResponse>();
        Assert.False(notReady!.IsCurrent);
        Assert.Empty(notReady.Lines);
        Assert.Equal(0, notReady.EventStorePosition);
        Assert.Equal(0, notReady.ProjectionTargetPosition);

        await transaction.CommitAsync(Token);
        using (var daemon = await Store.BuildProjectionDaemonAsync(tenant))
            await daemon.RebuildProjectionAsync<TrialBalanceProjection>(Token);
        using (var write = Store.LightweightSession(tenant))
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            if (reissue)
                await StatementIssuance.ReissueAsync(correction, StatementEnvelope(correction, tenant), write,
                    Store, tenants, context, TimeProvider.System, deadline.Token);
            else
                (await StatementIssuance.IssueAsync(issue, StatementEnvelope(issue, tenant), write,
                    Store, tenants, context, TimeProvider.System, deadline.Token))!.Execute(write);
            // The exclusive capture fence is gone before the artifact append/save.
            await using (var capture = Store.LightweightSession(tenant))
                Assert.True(await FinanceJournalFence.TryAcquireCaptureAsync(capture, deadline.Token));
            await write.SaveChangesAsync(deadline.Token);
        }
        using (var read = Store.QuerySession(tenant))
        {
            var artifact = (await read.Events.AggregateStreamAsync<StatementArtifact>(statementId, token: Token))!;
            Assert.Equal(reissue ? 2 : 1, artifact.Revisions.Count);
            if (reissue) Assert.Equal(original, artifact.Revisions[0]);
            var issued = artifact.Revisions[^1];
            Assert.Equal(higher, issued.EventWatermark);
            Assert.True(issued.ProjectionWatermark >= higher);
            Assert.Equal(new StatementBalanceSnapshot(150, 185), issued.Balances);
            Assert.Equal(new decimal[] { 10, 25 }, issued.Lines.Select(line => line.Amount).Order());
            Assert.Contains(issued.Lines, line => line.SourceEventId == movement.SourceEventId);
            Assert.DoesNotContain(issued.Lines, line => line.SourceEventId == prePeriod.SourceEventId);
            Assert.Equal(issued.EventWatermark, Assert.Single(((StatementContext)context).Published).EventWatermark);
        }
    }

    [Theory]
    [InlineData("demobank", false)]
    [InlineData("harborcu", false)]
    [InlineData("demobank", true)]
    [InlineData("harborcu", true)]
    public async Task StatementSnapshotExcludesOpeningOrMovementCommittedAfterCapture(string tenant, bool prePeriod)
    {
        var start = new DateOnly(2001, 1, 1);
        var account = Guid.NewGuid(); var product = Guid.NewGuid(); var period = Guid.NewGuid();
        await PostStatementJournalAsync(tenant, account, product, start.AddDays(-2), 100, "AccountOpened");
        using (var seed = Store.LightweightSession(tenant))
        {
            seed.Events.StartStream<AccountingPeriod>(period,
                new AccountingPeriodClosedEvent(tenant, period, start, Date, DateTimeOffset.UtcNow, 0, 0));
            await seed.SaveChangesAsync(Token);
        }
        using (var daemon = await Store.BuildProjectionDaemonAsync(tenant))
            await daemon.RebuildProjectionAsync<TrialBalanceProjection>(Token);
        using var write = Store.LightweightSession(tenant);
        var baseline = await StatementIssuance.BuildSnapshotAsync(write, Store, tenant, account, product, 1, start, Date, Token);
        var race = new EvidenceRace(period, 1, () => PostStatementJournalAsync(tenant, account, product,
            prePeriod ? start.AddDays(-1) : start, 75), beforeJournalRead: true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var captured = await StatementIssuance.BuildSnapshotAsync(write, EvidenceProxy.Wrap(Store, race), tenant,
            account, product, 1, start, Date, deadline.Token);
        Assert.True(race.Fired);
        Assert.True(race.JournalSequence > captured.EventWatermark);
        Assert.Equal(baseline.EventWatermark, captured.EventWatermark);
        Assert.Equal(baseline.ProjectionWatermark, captured.ProjectionWatermark);
        Assert.Equal(new StatementBalanceSnapshot(100, 100), captured.Balances);
        Assert.Empty(captured.Lines);
        using (var daemon = await Store.BuildProjectionDaemonAsync(tenant))
            await daemon.RebuildProjectionAsync<TrialBalanceProjection>(Token);
        var latest = await StatementIssuance.BuildSnapshotAsync(write, Store, tenant, account, product, 1, start, Date, Token);
        Assert.Equal(race.JournalSequence, latest.EventWatermark);
        Assert.Equal(new StatementBalanceSnapshot(prePeriod ? 175 : 100, 175), latest.Balances);
        if (prePeriod) Assert.Empty(latest.Lines);
        else Assert.Equal(75, Assert.Single(latest.Lines).Amount);
    }

    private static GLJournalPosted StatementJournal(Guid account, Guid product, DateOnly date, decimal amount,
        string? sourceType = null) => (GLJournalPosted)FinanceSlice5BalanceTests.Journal(
            account, product, date, amount, 0, sourceType).Data;

    private async Task<long> PostStatementJournalAsync(string tenant, Guid account, Guid product, DateOnly date,
        decimal amount, string? sourceType = null)
    {
        var posted = StatementJournal(account, product, date, amount, sourceType);
        using var write = Store.LightweightSession(tenant);
        (await GLJournalPosting.StartStreamAsync(posted, write, Token)).Execute(write);
        await write.SaveChangesAsync(Token);
        return Assert.Single(await write.Events.FetchStreamAsync(posted.SourceEventId, token: Token)).Sequence;
    }

    private static Envelope StatementEnvelope(object message, string tenant)
    {
        var envelope = CloseEnvelope(new CloseAccountingPeriodV1(tenant, Guid.NewGuid(), Guid.NewGuid(), Date, Date));
        envelope.Message = message;
        return envelope;
    }

    public class StatementContext : DispatchProxy
    {
        public string Tenant { get; set; } = "demobank";
        public List<StatementAvailableV1> Published { get; } = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        { "get_TenantId" => Tenant, "PublishAsync" => Publish(args!), _ => throw new NotSupportedException(method?.Name) };
        private ValueTask Publish(object?[] args)
        {
            Published.Add(Assert.IsType<StatementAvailableV1>(args[0]));
            return ValueTask.CompletedTask;
        }
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task RollbackReleasesWriterFenceAndDoesNotLeakToAnotherTenant(string tenant)
    {
        var otherTenant = tenant == "demobank" ? "harborcu" : "demobank";
        await using var connection = new NpgsqlConnection(fixture.Connection($"finance-{tenant}"));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        var options = SessionOptions.ForTransaction(transaction);
        options.TenantId = tenant;
        var journalId = Guid.NewGuid();
        using (var pending = Store.LightweightSession(options))
        {
            var posted = ((GLJournalPosted)FinanceSlice5BalanceTests.Journal(Guid.NewGuid(), Guid.NewGuid(), Date, 5, 0, "Deposit").Data)
                with { SourceEventId = journalId };
            (await GLJournalPosting.StartStreamAsync(posted, pending, Token)).Execute(pending);
            await pending.SaveChangesAsync(Token);
        }
        // Disposing the session must not release a fence owned by its external transaction.
        await using (var capture = Store.LightweightSession(tenant))
            Assert.False(await FinanceJournalFence.TryAcquireCaptureAsync(capture, Token));
        await using (var otherCapture = Store.LightweightSession(otherTenant))
            Assert.True(await FinanceJournalFence.TryAcquireCaptureAsync(otherCapture, Token));
        await transaction.RollbackAsync(Token);
        await using (var capture = Store.LightweightSession(tenant))
            Assert.True(await FinanceJournalFence.TryAcquireCaptureAsync(capture, Token));
        using var read = Store.QuerySession(tenant);
        Assert.Empty(await read.Events.FetchStreamAsync(journalId, token: Token));
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task CaptureFenceBlocksWritersBeforeTheyCanReserveJournalSequences(string tenant)
    {
        await using var capture = Store.LightweightSession(tenant);
        Assert.True(await FinanceJournalFence.TryAcquireCaptureAsync(capture, Token));
        var before = (await Store.Advanced.FetchEventStoreStatistics(tenant, Token)).EventSequenceNumber;
        await using var writer = Store.LightweightSession(tenant);
        var posted = (GLJournalPosted)FinanceSlice5BalanceTests.Journal(Guid.NewGuid(), Guid.NewGuid(), Date, 5, 0, "Deposit").Data;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancellation.CancelAfter(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GLJournalPosting.StartStreamAsync(posted, writer, cancellation.Token));
        Assert.Equal(before, (await Store.Advanced.FetchEventStoreStatistics(tenant, Token)).EventSequenceNumber);
        using var read = Store.QuerySession(tenant);
        Assert.Empty(await read.Events.FetchStreamAsync(posted.SourceEventId, token: Token));
    }

    private static Envelope CloseEnvelope(CloseAccountingPeriodV1 command)
    {
        var envelope = new Envelope(command) { TenantId = command.TenantId, Source = "CoreBanking.Finance.Service" };
        foreach (var (key, value) in new[] { ("authenticated_service_id", "finance-service"), ("actor_kind", "human"),
            ("actor", "synthetic-ops"), ("actor_id", "synthetic-ops"), ("issuer", $"http://localhost:18080/realms/{command.TenantId}"),
            ("tenant_id", command.TenantId), ("publisher", envelope.Source) }) envelope.Headers[key] = value;
        return envelope;
    }

    private async Task<Guid> SeedReadyAsync(string tenant)
    {
        var periodId = Guid.NewGuid();
        await CommitJournalAsync(tenant);
        using (var write = Store.LightweightSession(tenant))
        {
            foreach (var currency in new[] { "USD", "CAD", "EUR" })
            {
                write.Insert(new DailyAccrualCompletionReceipt { Id = Guid.NewGuid(), BusinessDate = Date, Currency = currency });
                write.Insert(new PeriodCapitalizationCompletionReceipt { Id = Guid.NewGuid(), PeriodId = periodId, BusinessDate = Date, Currency = currency });
            }
            var openings = await write.Events.QueryAllRawEvents()
                .Where(e => e.EventTypeName == "gl_journal_posted").ToListAsync(Token);
            foreach (var opening in openings.Select(e => (GLJournalPosted)e.Data)
                .Where(e => e.SourceFactType == nameof(CoreBanking.Accounts.Contracts.AccountOpened)))
                write.Insert(new DailyAccrualCompletionReceipt
                {
                    Id = Guid.NewGuid(), BusinessDate = Date, Currency = opening.Currency,
                    ProductId = opening.ProductId!.Value, ProductVersion = opening.ProductVersion!.Value
                });
            await write.SaveChangesAsync(Token);
        }
        using var daemon = await Store.BuildProjectionDaemonAsync(tenant);
        await daemon.RebuildProjectionAsync<TrialBalanceProjection>(Token);
        return periodId;
    }

    private async Task<long> CommitJournalAsync(string tenant)
    {
        var journalId = Guid.NewGuid();
        using (var write = Store.LightweightSession(tenant))
        {
            var journal = ((GLJournalPosted)FinanceSlice5BalanceTests.Journal(Guid.NewGuid(), Guid.NewGuid(), Date, 5, 0, "Deposit").Data)
                with { SourceEventId = journalId };
            var operation = await GLJournalPosting.StartStreamAsync(journal, write, Token);
            operation.Execute(write);
            await write.SaveChangesAsync(Token);
        }
        using var read = Store.QuerySession(tenant);
        return Assert.Single(await read.Events.FetchStreamAsync(journalId, token: Token)).Sequence;
    }

    public sealed class EvidenceRace(Guid periodId, int expectedReads, Func<Task<long>> commit, bool beforeJournalRead)
    {
        private int _periodReads;
        public bool Fired { get; private set; }
        public long JournalSequence { get; private set; }

        public bool IsFinalEvidenceRead(MethodInfo method, object?[]? args) =>
            beforeJournalRead
                ? method.Name == "LoadAsync" && method.IsGenericMethod &&
                  method.GetGenericArguments()[0] == typeof(TrialBalanceReadModel) && !Fired
                : method.Name == "AggregateStreamAsync" && method.IsGenericMethod &&
                  method.GetGenericArguments()[0] == typeof(AccountingPeriod) && args?[0] is Guid id && id == periodId &&
                  ++_periodReads == expectedReads;

        public async Task<T> AfterEvidenceAsync<T>(Task<T> read)
        {
            var result = await read;
            JournalSequence = await commit();
            Fired = true;
            return result;
        }
    }

    // Commit after a captured read result, either before journals are queried or after all
    // evidence reads. The latter previously raced with close's subsequent watermark capture.
    public class EvidenceProxy : DispatchProxy
    {
        private object _target = null!;
        private EvidenceRace _race = null!;
        public static T Wrap<T>(T target, EvidenceRace race) where T : class =>
            (T)Wrap(typeof(T), target, race);

        private static object Wrap(Type type, object target, EvidenceRace race)
        {
            var proxy = Create(type, typeof(EvidenceProxy));
            var state = (EvidenceProxy)proxy;
            state._target = target;
            state._race = race;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var method = targetMethod!;
            object? result;
            try { result = method.Invoke(_target, args); }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
            if (_race.IsFinalEvidenceRead(method, args))
                return typeof(EvidenceRace).GetMethod(nameof(EvidenceRace.AfterEvidenceAsync))!
                    .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(_race, [result]);
            return method.Name is "get_Events" or "LightweightSession"
                ? Wrap(method.ReturnType, result!, _race) : result;
        }
    }

    public class CloseContext : DispatchProxy
    {
        public string Tenant { get; set; } = "demobank";
        public List<AccountingPeriodClosedV1> Published { get; } = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        { "get_TenantId" => Tenant, "PublishAsync" => Publish(args!), _ => throw new NotSupportedException(method?.Name) };
        private ValueTask Publish(object?[] args)
        {
            Published.Add(Assert.IsType<AccountingPeriodClosedV1>(args[0]));
            return ValueTask.CompletedTask;
        }
    }
}
