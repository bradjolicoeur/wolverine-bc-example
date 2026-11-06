using System.Reflection;
using System.Text.Json;
using Alba;
using CoreBanking.Accruals.Service;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Features;
using CoreBanking.Finance.Service.Persistence;
using CoreBanking.ServiceDefaults;
using JasperFx.Events;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Wolverine;
using Xunit;

namespace CoreBanking.Tests;

public sealed class FinanceSlice5Tests(FinanceSlice5Fixture fixture) : IClassFixture<FinanceSlice5Fixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private IDocumentStore Store => fixture.Store;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateOnly Start = new(2001, 1, 1), End = new(2001, 1, 31);
    private BankTenantRegistry Tenants => fixture.Host.Services.GetRequiredService<BankTenantRegistry>();

    private async Task ProjectAsync(string tenant)
    {
        using var daemon = await Store.BuildProjectionDaemonAsync(tenant);
        await daemon.RebuildProjectionAsync<TrialBalanceProjection>(Token);
        await daemon.RebuildProjectionAsync<StatementProjection>(Token);
    }

    private async Task SeedAsync(string tenant, Guid account, Guid product, bool closed = true)
    {
        using var session = Store.LightweightSession(tenant);
        session.Events.StartStream<GLJournalTransaction>(account,
            FinanceSlice5BalanceTests.Journal(account, product, Start.AddDays(-1), 500, 1, "AccountOpened").Data);
        if (closed) session.Events.StartStream<AccountingPeriod>(Guid.NewGuid(),
            new AccountingPeriodClosedEvent(tenant, Guid.NewGuid(), Start, End, DateTimeOffset.UtcNow, 1, 1));
        await session.SaveChangesAsync(Token);
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task CollectionPreservesDuplicatePeriodsFiltersAccountsAndReportsPausedCaughtUpAndEmpty(string tenant)
    {
        var account = Guid.NewGuid(); var product = Guid.NewGuid();
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var other = Guid.NewGuid();
        await ProjectAsync(tenant);
        using (var read = Store.QuerySession(tenant))
        {
            var empty = await GetStatementsEndpoint.ReadAsync(account, new(), read, Store, TimeProvider.System, Token);
            Assert.Empty(empty.Items); Assert.True(empty.Freshness.IsFresh);
        }
        using (var session = Store.LightweightSession(tenant))
        {
            session.Events.StartStream<StatementArtifact>(first, Revision(tenant, first, account, product));
            session.Events.StartStream<StatementArtifact>(second, Revision(tenant, second, account, product));
            session.Events.StartStream<StatementArtifact>(other, Revision(tenant, other, Guid.NewGuid(), product));
            await session.SaveChangesAsync(Token);
        }
        using (var read = Store.QuerySession(tenant))
        {
            var paused = await GetStatementsEndpoint.ReadAsync(account, new(), read, Store, TimeProvider.System, Token);
            Assert.Empty(paused.Items); Assert.False(paused.Freshness.IsFresh); Assert.True(paused.Freshness.TargetPosition > 0);
        }
        await ProjectAsync(tenant);
        using (var read = Store.QuerySession(tenant))
        {
            var page = await GetStatementsEndpoint.ReadAsync(account, new(PageSize: 1), read, Store, TimeProvider.System, Token);
            Assert.Equal(2, page.TotalItems); Assert.Single(page.Items); Assert.True(page.HasNextPage); Assert.True(page.Freshness.IsFresh);
            var next = await GetStatementsEndpoint.ReadAsync(account, new(2, 1), read, Store, TimeProvider.System, Token);
            Assert.NotEqual(page.Items[0].StatementId, next.Items[0].StatementId);
            Assert.All(page.Items, item => Assert.Equal(account, item.AccountId));
            Assert.Equal("Unavailable", page.Items[0].BalanceStatus);
        }
        using (var session = Store.LightweightSession(tenant))
        {
            session.Events.Append(first, Revision(tenant, first, account, product) with { Revision = 2, Balances = new(0, 0) });
            await session.SaveChangesAsync(Token);
        }
        await ProjectAsync(tenant);
        var response = await fixture.Host.Scenario(s => { s.Get.Url($"/api/finance/accounts/{account}/statements");
            s.WithRequestHeader("test-role", "ops"); s.WithRequestHeader("test-tenant", tenant); s.StatusCodeShouldBeOk(); });
        using var json = JsonDocument.Parse((await response.ReadAsJsonAsync<JsonElement>()).GetRawText());
        var updated = json.RootElement.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("statementId").GetGuid() == first);
        Assert.Equal(2, updated.GetProperty("revision").GetInt32()); Assert.Equal("Available", updated.GetProperty("balanceStatus").GetString());
        var foreign = tenant == "demobank" ? "harborcu" : "demobank";
        await fixture.Host.Scenario(s => { s.Get.Url($"/api/finance/accounts/{account}/statements/{first}");
            s.WithRequestHeader("test-role", "auditor"); s.WithRequestHeader("test-tenant", foreign); s.StatusCodeShouldBe(404); });
        using var foreignRead = Store.QuerySession(foreign);
        Assert.Empty((await GetStatementsEndpoint.ReadAsync(account, new(), foreignRead, Store, TimeProvider.System, Token)).Items);
    }

    [Theory]
    [InlineData("ops", 200)]
    [InlineData("auditor", 200)]
    [InlineData("teller", 403)]
    [InlineData("customer-service", 403)]
    [InlineData("customer", 403)]
    public async Task FinanceReadPolicyAppliesToCollectionArtifactTrialBalancePeriodAndReadiness(string role, int status)
    {
        var statement = Guid.NewGuid(); var account = Guid.NewGuid(); var period = Guid.NewGuid();
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<StatementArtifact>(statement, Revision("demobank", statement, account, Guid.NewGuid()));
            write.Events.StartStream<AccountingPeriod>(period, new AccountingPeriodClosedEvent("demobank", period, Start, End, DateTimeOffset.UtcNow, 0, 0));
            await write.SaveChangesAsync(Token);
        }
        await ProjectAsync("demobank");
        foreach (var path in new[] { $"/api/finance/accounts/{account}/statements", $"/api/finance/accounts/{account}/statements/{statement}",
            "/api/finance/trial-balance", $"/api/finance/periods/{period}", $"/api/finance/periods/{period}/readiness?periodStart=2001-01-01&periodEnd=2001-01-31" })
            await fixture.Host.Scenario(s => { s.Get.Url(path); s.WithRequestHeader("test-role", role); s.StatusCodeShouldBe(status); });
        if (role == "auditor")
            foreach (var path in new[] { "/api/finance/statements", "/api/finance/statements/reissue", "/api/finance/periods/close" })
                await fixture.Host.Scenario(s => { s.Post.Url(path); s.WithRequestHeader("test-role", role); s.StatusCodeShouldBe(403); });
    }

    [Fact]
    public async Task ActualOldStoredJsonAndMixedRevisionsAgreeOnLiveArtifactApiAndRebuild()
    {
        var old = JsonSerializer.Deserialize<StatementRevisionIssuedEvent>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "CompatibilityFixtures", "statement-revision-issued.json")))!;
        var id = Guid.NewGuid(); var account = Guid.NewGuid(); old = old with { StatementId = id, AccountId = account };
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<StatementArtifact>(id, old);
            await write.SaveChangesAsync(Token);
        }
        // Store the actual legacy shape, not a new serialization carrying a null Balances member.
        await using (var connection = new NpgsqlConnection(fixture.Connection("finance-demobank")))
        {
            await connection.OpenAsync(Token);
            await using var command = new NpgsqlCommand($"update {fixture.Schema}.mt_events set data = data - 'Balances' - 'balances' - 'BalanceStatus' - 'balanceStatus' where stream_id = @id", connection);
            command.Parameters.AddWithValue("id", id); await command.ExecuteNonQueryAsync(Token);
        }
        await ProjectAsync("demobank");
        var legacy = await ArtifactJsonAsync(account, id);
        Assert.Equal("Unavailable", legacy.RootElement.GetProperty("balanceStatus").GetString());
        Assert.Equal(JsonValueKind.Null, legacy.RootElement.GetProperty("balances").ValueKind);
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.Append(id, old with { Revision = 2, ReplacesRevision = 1, Balances = new(0, 0) });
            await write.SaveChangesAsync(Token);
        }
        await ProjectAsync("demobank");
        using (var read = Store.QuerySession("demobank"))
        {
            var artifact = await read.Events.AggregateStreamAsync<StatementArtifact>(id, token: Token);
            var model = await read.LoadAsync<StatementReadModel>(id, Token);
            Assert.Equal(artifact!.Balances, model!.Balances); Assert.Null(model.Revisions[0].Balances);
            Assert.Equal(new StatementBalanceSnapshot(0, 0), model.Balances);
        }
        using var current = await ArtifactJsonAsync(account, id);
        Assert.Equal("Available", current.RootElement.GetProperty("balanceStatus").GetString());
        Assert.Equal(0, current.RootElement.GetProperty("balances").GetProperty("openingBalance").GetDecimal());
        Assert.Equal("Unavailable", current.RootElement.GetProperty("revisions")[0].GetProperty("balanceStatus").GetString());
        await ProjectAsync("demobank");
        using var rebuilt = await ArtifactJsonAsync(account, id);
        Assert.Equal(current.RootElement.GetProperty("revisions").GetRawText(), rebuilt.RootElement.GetProperty("revisions").GetRawText());
        legacy.Dispose();
    }

    [Fact]
    public async Task SnapshotGuardsClosedPresentFreshBalancedTrialBalanceAndReissueRetainsHistory()
    {
        var account = Guid.NewGuid(); var product = Guid.NewGuid(); var id = Guid.NewGuid();
        await SeedAsync("demobank", account, product, closed: false);
        using (var read = Store.LightweightSession("demobank"))
            await Assert.ThrowsAsync<InvalidOperationException>(() => StatementIssuance.BuildSnapshotAsync(read, Store, "demobank", account, product, 1, Start, End, Token));
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<AccountingPeriod>(Guid.NewGuid(), new AccountingPeriodClosedEvent("demobank", Guid.NewGuid(), Start, End, DateTimeOffset.UtcNow, 0, 0));
            await write.SaveChangesAsync(Token);
        }
        using (var read = Store.LightweightSession("demobank"))
            await Assert.ThrowsAsync<InvalidOperationException>(() => StatementIssuance.BuildSnapshotAsync(read, Store, "demobank", account, product, 1, Start, End, Token));
        await ProjectAsync("demobank");
        StatementSnapshot snapshot;
        using (var read = Store.LightweightSession("demobank"))
            snapshot = await StatementIssuance.BuildSnapshotAsync(read, Store, "demobank", account, product, 1, Start, End, Token);
        Assert.Equal(new StatementBalanceSnapshot(500, 500), snapshot.Balances);
        var old = StatementIssuance.CreateRevisionEvent("demobank", id, account, product, 1, "USD", Start, End, 1, null, null, snapshot, TimeProvider.System);
        using (var write = Store.LightweightSession("demobank")) { write.Events.StartStream<StatementArtifact>(id, old); await write.SaveChangesAsync(Token); }
        var issue = new IssueStatementV1("demobank", Guid.NewGuid(), id, account, product, 1, Start, End);
        using (var write = Store.LightweightSession("demobank"))
            Assert.Null(await StatementIssuance.IssueAsync(issue, Envelope(issue), write, Store, Tenants, Context(), TimeProvider.System, Token));
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<GLJournalTransaction>(Guid.NewGuid(), FinanceSlice5BalanceTests.Journal(account, product, Start.AddDays(-1), 50, 1).Data);
            write.Events.StartStream<GLJournalTransaction>(Guid.NewGuid(), FinanceSlice5BalanceTests.Journal(account, product, Start, -25, 1).Data);
            await write.SaveChangesAsync(Token);
        }
        await ProjectAsync("demobank");
        var correction = new ReissueStatementV1("demobank", Guid.NewGuid(), id, "Backdated correction");
        using (var write = Store.LightweightSession("demobank"))
        {
            await StatementIssuance.ReissueAsync(correction, Envelope(correction), write, Store, Tenants, Context(), TimeProvider.System, Token);
            await write.SaveChangesAsync(Token);
        }
        using (var read = Store.QuerySession("demobank"))
        {
            var artifact = await read.Events.AggregateStreamAsync<StatementArtifact>(id, token: Token);
            Assert.Equal(JsonSerializer.Serialize(old), JsonSerializer.Serialize(artifact!.Revisions[0]));
            Assert.Equal(new StatementBalanceSnapshot(550, 525), artifact.Balances);
            Assert.Equal(1, artifact.Revisions[1].ReplacesRevision);
            Assert.True(artifact.Revisions[1].EventWatermark > old.EventWatermark);
        }
        // Existing reissue semantics: each accepted invocation appends, even with the same correlation ID.
        using (var write = Store.LightweightSession("demobank"))
        {
            await StatementIssuance.ReissueAsync(correction, Envelope(correction), write, Store, Tenants, Context(), TimeProvider.System, Token);
            await write.SaveChangesAsync(Token);
        }
        using (var write = Store.LightweightSession("demobank"))
        {
            var balance = await write.LoadAsync<TrialBalanceReadModel>(TrialBalanceReadModel.ProjectionId, Token);
            balance!.Balances["USD"]["cash"] = 99999;
            write.Store(balance); await write.SaveChangesAsync(Token);
        }
        using (var read = Store.LightweightSession("demobank"))
            await Assert.ThrowsAsync<InvalidOperationException>(() => StatementIssuance.BuildSnapshotAsync(read, Store, "demobank", account, product, 1, Start, End, Token));
        using (var write = Store.LightweightSession("demobank")) { write.Delete<TrialBalanceReadModel>(TrialBalanceReadModel.ProjectionId); await write.SaveChangesAsync(Token); }
        using (var read = Store.LightweightSession("demobank"))
            await Assert.ThrowsAsync<InvalidOperationException>(() => StatementIssuance.BuildSnapshotAsync(read, Store, "demobank", account, product, 1, Start, End, Token));
    }


    [Fact]
    public async Task ReadinessObservesOwnerReceiptsEmptyCurrenciesAndCloseRevalidates()
    {
        var periodId = Guid.NewGuid();
        var start = new DateOnly(1999, 2, 27); var end = new DateOnly(1999, 2, 28);
        await ProjectAsync("demobank");
        using (var read = Store.QuerySession("demobank"))
        {
            var evidence = await AccountingPeriodEvidence.ReadAsync(read, Store, periodId, start, end, TimeProvider.System, Token);
            Assert.Equal(6, evidence.MissingDailyCompletions.Count);
            Assert.All(evidence.MissingDailyCompletions, d => Assert.Equal(Guid.Empty, d.ProductId));
            Assert.Equal(new[] { "CAD", "EUR", "USD" }, evidence.MissingCapitalizationCurrencies);
            Assert.False(evidence.Closed);
        }
        var receipts = new List<DailyAccrualCompletionReceipt>();
        using (var write = Store.LightweightSession("demobank"))
        {
            foreach (var day in new[] { start, end })
                foreach (var currency in new[] { "USD", "CAD", "EUR" })
                {
                    var receipt = new DailyAccrualCompletionReceipt { Id = Guid.NewGuid(), BusinessDate = day, Currency = currency };
                    receipts.Add(receipt); write.Insert(receipt);
                }
            foreach (var currency in new[] { "USD", "CAD", "EUR" }) write.Insert(new PeriodCapitalizationCompletionReceipt
            { Id = Guid.NewGuid(), PeriodId = periodId, BusinessDate = end, Currency = currency });
            await write.SaveChangesAsync(Token);
        }
        using (var read = Store.QuerySession("demobank"))
        {
            var evidence = await AccountingPeriodEvidence.ReadAsync(read, Store, periodId, start, end, TimeProvider.System, Token);
            Assert.Empty(evidence.MissingDailyCompletions); Assert.Empty(evidence.MissingCapitalizationCurrencies);
            Assert.True(evidence.TrialBalanceFresh); Assert.True(evidence.TrialBalanceBalanced);
        }
        // Readiness is advisory; a missing receipt after observation is still rejected by close.
        using (var write = Store.LightweightSession("demobank")) { write.Delete(receipts[0]); await write.SaveChangesAsync(Token); }
        var close = new CloseAccountingPeriodV1("demobank", Guid.NewGuid(), periodId, start, end);
        using (var write = Store.LightweightSession("demobank"))
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => AccountingPeriodCloseHandler.Handle(close,
                Envelope(close), write, Store, Tenants, Context(), NullLogger<AccountingPeriod>.Instance, TimeProvider.System, Token));
            Assert.Contains("empty-batch completion", failure.Message);
        }
        using (var read = Store.QuerySession("harborcu"))
        {
            var foreign = await AccountingPeriodEvidence.ReadAsync(read, Store, periodId, start, end, TimeProvider.System, Token);
            Assert.Equal(6, foreign.MissingDailyCompletions.Count); Assert.False(foreign.Closed);
        }
        var account = Guid.NewGuid(); var product = Guid.NewGuid();
        using (var write = Store.LightweightSession("demobank"))
        {
            write.Events.StartStream<GLJournalTransaction>(account,
                FinanceSlice5BalanceTests.Journal(account, product, start, 0, 1, "AccountOpened").Data);
            await write.SaveChangesAsync(Token);
        }
        using (var read = Store.QuerySession("demobank"))
        {
            var stale = await AccountingPeriodEvidence.ReadAsync(read, Store, periodId, start, end, TimeProvider.System, Token);
            Assert.False(stale.TrialBalanceFresh);
            Assert.Equal(2, stale.MissingDailyCompletions.Count);
            Assert.All(stale.MissingDailyCompletions, d => Assert.Equal(product, d.ProductId));
            Assert.Empty(stale.MissingCapitalizationCurrencies);
        }
        await ProjectAsync("demobank");
        using (var write = Store.LightweightSession("demobank"))
        {
            var balance = await write.LoadAsync<TrialBalanceReadModel>(TrialBalanceReadModel.ProjectionId, Token);
            balance!.Balances["USD"]["cash"] = 123456; write.Store(balance); await write.SaveChangesAsync(Token);
        }
        using (var read = Store.QuerySession("demobank"))
            Assert.False((await AccountingPeriodEvidence.ReadAsync(read, Store, periodId, start, end, TimeProvider.System, Token)).TrialBalanceBalanced);
        using (var write = Store.LightweightSession("demobank")) { write.Delete<TrialBalanceReadModel>(TrialBalanceReadModel.ProjectionId); await write.SaveChangesAsync(Token); }
        using (var read = Store.QuerySession("demobank"))
        {
            var absent = await AccountingPeriodEvidence.ReadAsync(read, Store, periodId, start, end, TimeProvider.System, Token);
            Assert.False(absent.TrialBalanceFresh); Assert.Null(absent.TrialBalanceBalanced);
        }
        await ProjectAsync("demobank");
    }

    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task AccrualInputEndpointReturnsOnlyRequestedDatedInputsWithTenantIsolation(string tenant)
    {
        var account = Guid.NewGuid(); var transaction = Guid.NewGuid(); var missing = Guid.NewGuid(); var product = Guid.NewGuid();
        var store = fixture.Accruals.DocumentStore();
        using (var write = store.LightweightSession(tenant))
        {
            write.Insert(new AccrualAccountSnapshot { Id = account, TenantId = tenant, OpeningBalance = 500m,
                Currency = tenant == "demobank" ? "USD" : "CAD",
                OpeningBusinessDate = Start, Terms = new AccountProductTermsSnapshotV1(product, 1, Start,
                    tenant == "demobank" ? "USD" : "CAD", 0.02m, [], "Actual365", "ToEven"),
                Transactions = [new(transaction, "Deposit", 5, tenant == "demobank" ? "USD" : "CAD", Start, null, 999)] });
            await write.SaveChangesAsync(Token);
        }
        var path = $"/api/tenants/{tenant}/accruals/accounts/{account}/input-status?businessDate=2001-01-01&sourceEventIds={account},{transaction},{missing}";
        var result = await fixture.Accruals.Scenario(s => { s.Get.Url(path); s.WithRequestHeader("test-role", "ops");
            s.WithRequestHeader("test-tenant", tenant); s.StatusCodeShouldBeOk(); });
        var responseJson = await result.ReadAsJsonAsync<JsonElement>();
        Assert.Equal(product, responseJson.GetProperty("productId").GetGuid());
        Assert.Equal(1, responseJson.GetProperty("productVersion").GetInt32());
        var termsJson = responseJson.GetProperty("terms");
        Assert.Equal(product, termsJson.GetProperty("productId").GetGuid());
        Assert.Equal(1, termsJson.GetProperty("productVersion").GetInt32());
        Assert.Equal("2001-01-01", termsJson.GetProperty("effectiveFrom").GetString());
        Assert.Equal(tenant == "demobank" ? "USD" : "CAD", termsJson.GetProperty("currency").GetString());
        Assert.Equal(0.02m, termsJson.GetProperty("annualInterestRate").GetDecimal());
        Assert.Empty(termsJson.GetProperty("feeRules").EnumerateArray());
        Assert.Equal("Actual365", termsJson.GetProperty("dayCountConvention").GetString());
        Assert.Equal("ToEven", termsJson.GetProperty("roundingPolicy").GetString());
        var body = JsonSerializer.Deserialize<CoreBanking.Accruals.Service.Features.AccrualInputEvidenceResponse>(
            responseJson.GetRawText(), JsonOptions);
        Assert.True(body!.OpeningObserved); Assert.Equal(product, body.ProductId);
        Assert.Equal(500m, body.OpeningBalance);
        Assert.NotNull(body.Terms);
        Assert.Equal(product, body.Terms.ProductId); Assert.Equal(1, body.Terms.ProductVersion);
        Assert.Equal(Start, body.Terms.EffectiveFrom);
        Assert.Equal(tenant == "demobank" ? "USD" : "CAD", body.Terms.Currency);
        Assert.Equal(0.02m, body.Terms.AnnualInterestRate); Assert.Empty(body.Terms.FeeRules);
        Assert.Equal("Actual365", body.Terms.DayCountConvention); Assert.Equal("ToEven", body.Terms.RoundingPolicy);
        Assert.Equal(new[] { account, transaction }, body.ObservedSourceEventIds); Assert.Equal(new[] { missing }, body.MissingSourceEventIds);
        foreach (var role in new[] { "auditor", "teller", "customer-service", "customer" })
            await fixture.Accruals.Scenario(s => { s.Get.Url(path); s.WithRequestHeader("test-role", role);
                s.WithRequestHeader("test-tenant", tenant); s.StatusCodeShouldBe(403); });
        var foreign = tenant == "demobank" ? "harborcu" : "demobank";
        await fixture.Accruals.Scenario(s => { s.Get.Url(path); s.WithRequestHeader("test-role", "ops");
            s.WithRequestHeader("test-tenant", foreign); s.StatusCodeShouldBe(403); });
        var unknown = await fixture.Accruals.Scenario(s => { s.Get.Url(path.Replace($"/tenants/{tenant}/", $"/tenants/{foreign}/"));
            s.WithRequestHeader("test-role", "ops"); s.WithRequestHeader("test-tenant", foreign); s.StatusCodeShouldBeOk(); });
        var absent = await unknown.ReadAsJsonAsync<CoreBanking.Accruals.Service.Features.AccrualInputEvidenceResponse>();
        Assert.False(absent!.OpeningObserved); Assert.Null(absent.OpeningBusinessDate);
        Assert.Null(absent.OpeningBalance); Assert.Null(absent.Terms);
        Assert.Equal(new[] { account, transaction, missing }, absent.MissingSourceEventIds);
        await fixture.Accruals.Scenario(s => { s.Get.Url(path + "&unknown=yes"); s.WithRequestHeader("test-role", "ops");
            s.WithRequestHeader("test-tenant", tenant); s.StatusCodeShouldBe(400); });
    }

    [Fact]
    public async Task ExplicitLegacyReissueUpgradesOnlyNewRevisionAndConcurrentReissuesCannotLoseHistory()
    {
        var account = Guid.NewGuid(); var product = Guid.NewGuid(); var id = Guid.NewGuid();
        await SeedAsync("demobank", account, product);
        var legacy = Revision("demobank", id, account, product);
        using (var write = Store.LightweightSession("demobank")) { write.Events.StartStream<StatementArtifact>(id, legacy); await write.SaveChangesAsync(Token); }
        await ProjectAsync("demobank");
        var issue = new IssueStatementV1("demobank", Guid.NewGuid(), id, account, product, 1, Start, End);
        using (var write = Store.LightweightSession("demobank"))
            Assert.Null(await StatementIssuance.IssueAsync(issue, Envelope(issue), write, Store, Tenants, Context(), TimeProvider.System, Token));
        var correction = new ReissueStatementV1("demobank", Guid.NewGuid(), id, "Explicit legacy upgrade");
        using var first = Store.LightweightSession("demobank");
        using var second = Store.LightweightSession("demobank");
        // Both sessions fetch the same revision before either commits: deterministic optimistic race.
        await StatementIssuance.ReissueAsync(correction, Envelope(correction), first, Store, Tenants, Context(), TimeProvider.System, Token);
        await StatementIssuance.ReissueAsync(correction, Envelope(correction), second, Store, Tenants, Context(), TimeProvider.System, Token);
        await first.SaveChangesAsync(Token);
        var concurrency = await Assert.ThrowsAnyAsync<Exception>(() => second.SaveChangesAsync(Token));
        Assert.Equal("EventStreamUnexpectedMaxEventIdException", concurrency.GetType().Name);
        using (var fresh = Store.LightweightSession("demobank"))
        {
            await StatementIssuance.ReissueAsync(correction, Envelope(correction), fresh, Store, Tenants, Context(), TimeProvider.System, Token);
            await fresh.SaveChangesAsync(Token);
        }
        await ProjectAsync("demobank");
        using (var read = Store.QuerySession("demobank"))
        {
            var artifact = await read.Events.AggregateStreamAsync<StatementArtifact>(id, token: Token);
            Assert.Equal(3, artifact!.CurrentRevision); Assert.Equal(3, artifact.Revisions.Count);
            Assert.Null(artifact.Revisions[0].Balances);
            Assert.Equal(new StatementBalanceSnapshot(500, 500), artifact.Revisions[1].Balances);
            Assert.Equal(2, artifact.Revisions[2].ReplacesRevision);
        }
    }


    [Theory]
    [InlineData("demobank")]
    [InlineData("harborcu")]
    public async Task NewIssueWritesAvailableSnapshotAndInitialCollisionReconcilesWithoutSecondRevision(string tenant)
    {
        var account = Guid.NewGuid(); var product = Guid.NewGuid(); var id = Guid.NewGuid();
        await SeedAsync(tenant, account, product);
        await ProjectAsync(tenant);
        var issue = new IssueStatementV1(tenant, Guid.NewGuid(), id, account, product, 1, Start, End);
        using var first = Store.LightweightSession(tenant);
        using var second = Store.LightweightSession(tenant);
        var firstOp = await StatementIssuance.IssueAsync(issue, Envelope(issue, tenant), first, Store, Tenants, Context(tenant), TimeProvider.System, Token);
        var secondOp = await StatementIssuance.IssueAsync(issue, Envelope(issue, tenant), second, Store, Tenants, Context(tenant), TimeProvider.System, Token);
        Assert.NotNull(firstOp); Assert.NotNull(secondOp);
        firstOp.Execute(first); secondOp.Execute(second);
        await first.SaveChangesAsync(Token);
        var collision = await Assert.ThrowsAnyAsync<Exception>(() => second.SaveChangesAsync(Token));
        Assert.Equal("ExistingStreamIdCollisionException", collision.GetType().Name);
        using (var fresh = Store.LightweightSession(tenant))
            Assert.Null(await StatementIssuance.IssueAsync(issue, Envelope(issue, tenant), fresh, Store, Tenants, Context(tenant), TimeProvider.System, Token));
        await ProjectAsync(tenant);
        using (var read = Store.QuerySession(tenant))
        {
            var artifact = await read.Events.AggregateStreamAsync<StatementArtifact>(id, token: Token);
            Assert.Single(artifact!.Revisions); Assert.Equal(new StatementBalanceSnapshot(500, 500), artifact.Balances);
            var response = await fixture.Host.Scenario(s => { s.Get.Url($"/api/finance/accounts/{account}/statements/{id}");
                s.WithRequestHeader("test-role", "ops"); s.WithRequestHeader("test-tenant", tenant); s.StatusCodeShouldBeOk(); });
            var dto = await response.ReadAsJsonAsync<GetStatementResponse>();
            Assert.Equal(artifact.Balances, dto!.Balances); Assert.Equal("Available", dto.BalanceStatus);
        }
    }


    [Theory]
    [InlineData("demobank", "USD")]
    [InlineData("harborcu", "CAD")]
    public async Task RealFinancePostingMappingsProduceSignedOpeningDepositsWithdrawalsInterestFeesOnArtifact(string tenant, string currency)
    {
        var account = Guid.NewGuid(); var product = Guid.NewGuid(); var id = Guid.NewGuid();
        var opening = new CoreBanking.Accounts.Contracts.AccountOpened(account, tenant, 500, currency, DateTimeOffset.UtcNow)
        { BusinessDate = Start.AddDays(-1), PartyId = Guid.NewGuid().ToString("D"),
            Terms = new(product, 1, Start.AddDays(-1), currency, 0.02m, [], "Actual365", "ToEven") };
        Envelope AccountsEnvelope(object fact, Guid sourceId)
        {
            var envelope = Envelope(fact, tenant);
            envelope.Source = "CoreBanking.Accounts.Api"; envelope.UserName = "synthetic-ops";
            envelope.Headers["publisher"] = envelope.Source;
            envelope.Headers["authenticated_service_id"] = "accounts-service";
            envelope.Headers["source_event_id"] = sourceId.ToString("D");
            return envelope;
        }
        using (var write = Store.LightweightSession(tenant))
        {
            var op = await AccountOpenedHandler.Handle(opening, AccountsEnvelope(opening, account), write,
                Tenants, NullLogger<GLJournalTransaction>.Instance, Token);
            op!.Execute(write); await write.SaveChangesAsync(Token);
        }
        foreach (var (type, amount) in new[] { ("Deposit", 100m), ("Withdrawal", 25m) })
        {
            var sourceId = Guid.NewGuid();
            var transaction = new AccountTransactionPostedV1(tenant, Guid.NewGuid(), account, product, 1,
                sourceId, sourceId, sourceId.ToString("D"), Start, amount, currency, type);
            using var write = Store.LightweightSession(tenant);
            var op = await AccountTransactionPostedHandler.Handle(transaction, AccountsEnvelope(transaction, sourceId),
                write, Tenants, NullLogger<GLJournalTransaction>.Instance, TimeProvider.System, Token);
            op!.Execute(write); await write.SaveChangesAsync(Token);
        }
        foreach (var (type, amount) in new[] { ("InterestAccruedV1", 2m), ("FeeAssessedV1", 1m) })
        {
            var fact = new AccrualJournalFact(tenant, Guid.NewGuid(), account, product, 1, Guid.NewGuid(), End,
                amount, currency, type, null, null, "slice5-source");
            var envelope = Envelope(fact, tenant); envelope.Source = "CoreBanking.Accruals.Service";
            foreach (var (key, value) in new[] { ("publisher", envelope.Source), ("actor_kind", "service"),
                ("actor", envelope.Source), ("actor_id", "accruals-service"), ("issuer", "rabbitmq"),
                ("authenticated_service_id", "accruals-service") }) envelope.Headers[key] = value;
            using var write = Store.LightweightSession(tenant);
            var op = await AccrualFactJournalPosting.PostAsync(fact, envelope, write, Tenants,
                NullLogger<GLJournalTransaction>.Instance, TimeProvider.System, Token);
            op!.Execute(write); await write.SaveChangesAsync(Token);
        }
        using (var write = Store.LightweightSession(tenant))
        {
            var period = Guid.NewGuid();
            write.Events.StartStream<AccountingPeriod>(period, new AccountingPeriodClosedEvent(tenant, period,
                Start, End, DateTimeOffset.UtcNow, 0, 0));
            await write.SaveChangesAsync(Token);
        }
        await ProjectAsync(tenant);
        var issue = new IssueStatementV1(tenant, Guid.NewGuid(), id, account, product, 1, Start, End);
        using (var write = Store.LightweightSession(tenant))
        {
            var op = await StatementIssuance.IssueAsync(issue, Envelope(issue, tenant), write, Store, Tenants,
                Context(tenant), TimeProvider.System, Token);
            op!.Execute(write); await write.SaveChangesAsync(Token);
        }
        await ProjectAsync(tenant);
        var response = await fixture.Host.Scenario(s => { s.Get.Url($"/api/finance/accounts/{account}/statements/{id}");
            s.WithRequestHeader("test-role", "ops"); s.WithRequestHeader("test-tenant", tenant); s.StatusCodeShouldBeOk(); });
        var artifact = await response.ReadAsJsonAsync<GetStatementResponse>();
        Assert.Equal(new StatementBalanceSnapshot(500, 576), artifact!.Balances);
        Assert.Equal(currency, artifact.Currency);
        Assert.Equal(new decimal[] { -25, -1, 2, 100 }, artifact.Revisions[0].Lines.Select(l => l.Amount).Order());
        Assert.Equal(artifact.Balances!.OpeningBalance + artifact.Revisions[0].Lines.Sum(l => l.Amount), artifact.Balances!.ClosingBalance);
        Assert.True(artifact.IsFresh);
    }

    private async Task<JsonDocument> ArtifactJsonAsync(Guid account, Guid id)
    {
        var result = await fixture.Host.Scenario(s => { s.Get.Url($"/api/finance/accounts/{account}/statements/{id}");
            s.WithRequestHeader("test-role", "ops"); s.StatusCodeShouldBeOk(); });
        return JsonDocument.Parse((await result.ReadAsJsonAsync<JsonElement>()).GetRawText());
    }

    private static StatementRevisionIssuedEvent Revision(string tenant, Guid id, Guid account, Guid product) =>
        new(tenant, id, account, product, 1, "USD", Start, End, 1, null, null, DateTimeOffset.UtcNow, 0, 0, []);

    private static Envelope Envelope(object message, string tenant = "demobank")
    {
        var e = new Envelope(message) { TenantId = tenant, Source = "CoreBanking.Finance.Service" };
        foreach (var (key, value) in new[] { ("authenticated_service_id", "finance-service"), ("actor_kind", "human"),
            ("actor", "synthetic-ops"), ("actor_id", "synthetic-ops"), ("issuer", $"http://localhost:18080/realms/{tenant}"),
            ("tenant_id", tenant), ("publisher", "CoreBanking.Finance.Service") }) e.Headers[key] = value;
        return e;
    }
    private static IMessageContext Context(string tenant = "demobank")
    {
        var context = DispatchProxy.Create<IMessageContext, StatementContext>();
        ((StatementContext)context).Tenant = tenant;
        return context;
    }
    public class StatementContext : DispatchProxy
    {
        public string Tenant { get; set; } = "demobank";
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        { "get_TenantId" => Tenant, "PublishAsync" => ValueTask.CompletedTask, _ => throw new NotSupportedException(method?.Name) };
    }
}
