using System.Text.Json;
using CoreBanking.Accruals.Service;
using CoreBanking.Accruals.Service.Features;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Features;
using CoreBanking.Finance.Service.Persistence;
using JasperFx.Events;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace CoreBanking.Tests;

public sealed class FinanceSlice5BalanceTests
{
    private static readonly Guid Account = Guid.NewGuid(), Product = Guid.NewGuid();
    private static readonly DateOnly Start = new(2001, 1, 1), End = new(2001, 1, 31);

    internal static IEvent Journal(Guid account, Guid product, DateOnly? date, decimal signed, long sequence,
        string? sourceType = null, string currency = "USD", int productVersion = 1) => new Event<GLJournalPosted>(
        new(account, currency, [new("cash", signed), new("deposit-liability", -signed)],
            DateTimeOffset.Parse("2026-11-04T20:00:00Z"), product, productVersion, date, Guid.NewGuid(),
            SourceFactType: sourceType)) { Sequence = sequence, Id = Guid.NewGuid() };

    [Fact]
    public void LedgerBalancesUseHistoricalDatesSignedLiabilityLegsAndOneCapturedWatermark()
    {
        var events = new[] { Journal(Account, Product, Start.AddDays(-1), 500, 1, "AccountOpened"),
            Journal(Account, Product, Start, 100, 2), Journal(Account, Product, End, -25, 3),
            Journal(Account, Product, End, 2, 4, "InterestAccruedV1"), Journal(Account, Product, End, -1, 5, "FeeAssessedV1"),
            Journal(Account, Product, End.AddDays(1), 999, 6),
            Journal(Account, Product, Start.AddDays(-1), 1000, 7),
            Journal(Guid.NewGuid(), Product, Start, 9999, 5, currency: "CAD") };
        var snapshot = StatementIssuance.CalculateSnapshot(events, 6, 6, Account, Product, 1, Start, End);
        Assert.Equal(new StatementBalanceSnapshot(500, 576), snapshot.Balances);
        Assert.Equal(new decimal[] { 100, -25, 2, -1 }.Order(), snapshot.Lines.Select(l => l.Amount).Order());
        Assert.All(snapshot.Lines, l => Assert.Equal("deposit-liability", l.Account));
        Assert.Equal(6, snapshot.EventWatermark);
        Assert.Equal(6, snapshot.ProjectionWatermark);
        var reissue = StatementIssuance.CalculateSnapshot(events, 7, 7, Account, Product, 1, Start, End);
        Assert.Equal(new StatementBalanceSnapshot(1500, 1576), reissue.Balances);
        Assert.Equal(500, snapshot.Balances!.OpeningBalance);
    }

    [Theory]
    [InlineData(-1, 500, 500, 500)]
    [InlineData(0, 500, 0, 500)]
    [InlineData(30, 500, 0, 500)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(-1, 0, 0, 0)]
    public void BoundaryAndZeroOpeningAreNotGuessed(int days, decimal amount, decimal opening, decimal closing)
    {
        var snapshot = StatementIssuance.CalculateSnapshot([Journal(Account, Product, Start.AddDays(days), amount, 1, "AccountOpened")],
            1, 1, Account, Product, 1, Start, End);
        Assert.Equal(opening, snapshot.Balances!.OpeningBalance);
        Assert.Equal(closing, snapshot.Balances!.ClosingBalance);
    }

    [Fact]
    public void AccountHistoryAcrossProductLabelsPreservesDecimalsAndNegativeResults()
    {
        var events = new[] { Journal(Account, Product, Start.AddDays(-1), 0.01m, 1, "AccountOpened"),
            Journal(Account, Guid.NewGuid(), Start, -1.02m, 2, productVersion: 7) };
        var snapshot = StatementIssuance.CalculateSnapshot(events, 2, 2, Account, Product, 1, Start, End);
        Assert.Equal(-1.01m, snapshot.Balances!.ClosingBalance);
        Assert.Equal(0.01m, snapshot.Balances!.OpeningBalance);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("undated-opening")]
    [InlineData("undated-movement")]
    [InlineData("product")]
    [InlineData("version")]
    [InlineData("late-opening")]
    [InlineData("duplicate-opening")]
    public void MissingOrUnprovableOpeningEvidenceMakesBalancesUnavailableWithoutBlocking(string mutation)
    {
        var opening = Journal(Account, mutation == "product" ? Guid.NewGuid() : Product,
            mutation == "undated-opening" ? null : mutation == "late-opening" ? End.AddDays(1) : Start,
            0, 1, mutation == "missing" ? "Unproven" : "AccountOpened", productVersion: mutation == "version" ? 2 : 1);
        var events = new List<IEvent> { opening };
        if (mutation == "undated-movement") events.Add(Journal(Account, Product, null, 1, 2));
        if (mutation == "duplicate-opening") events.Add(Journal(Account, Product, Start, 0, 2, "AccountOpened"));
        var snapshot = StatementIssuance.CalculateSnapshot(events, 2, 2, Account, Product, 1, Start, End);
        Assert.Null(snapshot.Balances);
    }

    [Fact]
    public void ConflictingCurrenciesStillRefuseAStatementSnapshot()
    {
        var events = new[] { Journal(Account, Product, Start, 0, 1, "AccountOpened"),
            Journal(Account, Product, Start, 1, 2, currency: "CAD") };
        Assert.Throws<InvalidOperationException>(() => StatementIssuance.CalculateSnapshot(events, 2, 2, Account, Product, 1, Start, End));
    }

    [Theory]
    [InlineData("currency")]
    [InlineData("version")]
    [InlineData("arithmetic")]
    public void RevisionFactoryRejectsInvalidSnapshot(string mutation)
    {
        var snapshot = new StatementSnapshot(1, 1, mutation == "currency" ? "CAD" : "USD", [],
            new(0, mutation == "arithmetic" ? 1 : 0, mutation == "version" ? 2 : 1));
        Assert.Throws<InvalidOperationException>(() => StatementIssuance.CreateRevisionEvent("demobank", Guid.NewGuid(),
            Account, Product, 1, "USD", Start, End, 1, null, null, snapshot, TimeProvider.System));
    }

    [Fact]
    public void RevisionFactoryPreservesUnavailableBalanceStatus()
    {
        var snapshot = new StatementSnapshot(1, 1, "USD", [], null);
        var revision = StatementIssuance.CreateRevisionEvent("demobank", Guid.NewGuid(), Account, Product, 1,
            "USD", Start, End, 1, null, null, snapshot, TimeProvider.System);
        Assert.Null(revision.Balances);
        Assert.Equal("Unavailable", revision.BalanceStatus);
    }

    [Fact]
    public void MissingBalancesInActualStoredPayloadStayNullAndMixedFoldsNeverCarryForwardValues()
    {
        var old = JsonSerializer.Deserialize<StatementRevisionIssuedEvent>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "CompatibilityFixtures", "statement-revision-issued.json")))!;
        Assert.Null(old.Balances);
        var newRevision = old with { Revision = 2, ReplacesRevision = 1, Balances = new(0, 0) };
        var artifact = new StatementArtifact();
        artifact.Apply(old); artifact.Apply(newRevision);
        Assert.Equal("Unavailable", artifact.Revisions[0].BalanceStatus);
        Assert.Equal("Available", artifact.Revisions[1].BalanceStatus);
        Assert.Equal(0, artifact.Balances!.ClosingBalance);
        artifact.Apply(old with { Revision = 3 });
        Assert.Null(artifact.Balances);
        var projection = new StatementProjection();
        var model = projection.Create(new Event<StatementRevisionIssuedEvent>(old));
        projection.Apply(new Event<StatementRevisionIssuedEvent>(newRevision), model);
        projection.Apply(new Event<StatementRevisionIssuedEvent>(old with { Revision = 3 }), model);
        Assert.Null(model.Balances);
        Assert.Null(model.Revisions[0].Balances);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("page=2147483647&pageSize=100")]
    [InlineData("page=1&page=2")]
    [InlineData("tenantId=harborcu")]
    [InlineData("page=1.5")]
    public void CollectionParserRejectsInvalidOrUnboundedQueries(string text) =>
        Assert.False(GetStatementsEndpoint.TryParse(Query(text), out _));

    [Theory]
    [InlineData("businessDate=2001-01-01&sourceEventIds=bad")]
    [InlineData("businessDate=2001-1-1")]
    [InlineData("businessDate=2001-01-01&businessDate=2001-01-02")]
    [InlineData("businessDate=2001-01-01&tenantId=harborcu")]
    [InlineData("businessDate=2001-01-01&sourceEventIds=00000000-0000-0000-0000-000000000000")]
    public void InputParserRejectsMalformedAndUnknownQueries(string text) =>
        Assert.False(GetAccrualInputEvidenceEndpoint.TryParse(Query(text), out _));

    [Fact]
    public void InputParserLimitsUniqueIdsAndAllowsOpeningOnlyQuery()
    {
        var ids = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray();
        Assert.True(GetAccrualInputEvidenceEndpoint.TryParse(Query($"businessDate=2001-01-01&sourceEventIds={string.Join(',', ids)}"), out var parsed));
        Assert.Equal(ids, parsed!.SourceEventIds);
        Assert.False(GetAccrualInputEvidenceEndpoint.TryParse(Query($"businessDate=2001-01-01&sourceEventIds={ids[0]},{ids[0]}"), out _));
        Assert.False(GetAccrualInputEvidenceEndpoint.TryParse(Query($"businessDate=2001-01-01&sourceEventIds={string.Join(',', ids)},{Guid.NewGuid()}"), out _));
        Assert.True(GetAccrualInputEvidenceEndpoint.TryParse(Query("businessDate=2001-01-01"), out _));
    }

    [Fact]
    public void InputObservationUsesExactDatedIdsNotHighVersionsAndHandlesOutOfOrderArrival()
    {
        var earlier = Guid.NewGuid(); var missing = Guid.NewGuid(); var later = Guid.NewGuid();
        var query = new AccrualInputEvidenceQuery(Start, [Account, earlier, missing, later]);
        var absent = GetAccrualInputEvidenceEndpoint.Observe(Account, query, null, DateTimeOffset.UnixEpoch);
        Assert.False(absent.OpeningObserved); Assert.Equal(query.SourceEventIds, absent.MissingSourceEventIds);
        var snapshot = new AccrualAccountSnapshot { Id = Account, OpeningBusinessDate = Start, Currency = "USD",
            Terms = new AccountProductTermsSnapshotV1(Product, 1, Start, "USD", 0.02m, [], "Actual365", "ToEven"),
            LifecycleStreamVersion = 999,
            Transactions = [ new(earlier, "Deposit", 10, "USD", Start, null, 100),
                new(later, "Deposit", 20, "USD", End, null, 999) ] };
        var observed = GetAccrualInputEvidenceEndpoint.Observe(Account, query, snapshot, DateTimeOffset.UnixEpoch);
        Assert.Equal(new[] { Account, earlier }, observed.ObservedSourceEventIds);
        Assert.Equal(new[] { missing, later }, observed.MissingSourceEventIds);
        Assert.Equal(Product, observed.ProductId); Assert.Equal(1, observed.ProductVersion);
        snapshot.Transactions.Add(new(missing, "Withdrawal", 1, "USD", Start, null, 2));
        Assert.Equal(new[] { later }, GetAccrualInputEvidenceEndpoint.Observe(Account, query, snapshot, DateTimeOffset.UnixEpoch).MissingSourceEventIds);
        Assert.False(GetAccrualInputEvidenceEndpoint.Observe(Account, query with { BusinessDate = Start.AddDays(-1) }, snapshot, DateTimeOffset.UnixEpoch).OpeningObserved);
        var incomplete = GetAccrualInputEvidenceEndpoint.Observe(Account, query,
            new AccrualAccountSnapshot { Id = Account, OpeningBalance = 500, OpeningBusinessDate = Start, Currency = "USD" },
            DateTimeOffset.UnixEpoch);
        Assert.True(incomplete.OpeningObserved); Assert.Equal(500m, incomplete.OpeningBalance);
        Assert.Null(incomplete.Terms);
    }

    internal static IQueryCollection Query(string text) => new QueryCollection(
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(text));
}
