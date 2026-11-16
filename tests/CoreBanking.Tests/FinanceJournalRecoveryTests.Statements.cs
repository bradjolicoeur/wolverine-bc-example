using System.Security.Claims;
using System.Text.Json;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Features;
using CoreBanking.Finance.Service.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Http;
using Wolverine;
using Xunit;

namespace CoreBanking.Tests;

public sealed partial class FinanceJournalRecoveryTests
{
    [Theory]
    [InlineData("demobank", "USD")]
    [InlineData("harborcu", "CAD")]
    public async Task StatementSnapshotsMatchSourceFactsAndRecoverFromIndependentProjectionLag(
        string tenant, string currency)
    {
        await using var harness = await FinanceTestHarness.StartAsync(fixture);
        var otherTenant = tenant == "demobank" ? "harborcu" : "demobank";
        var account = Guid.NewGuid();
        var product = Guid.NewGuid();
        var statementId = Guid.NewGuid();
        var start = new DateOnly(2026, 1, 1);
        var end = new DateOnly(2026, 1, 31);

        GLJournalPosted Fact(DateOnly? date, decimal amount) =>
            new(account, currency,
                [new GLJournalLine("synthetic-cash", amount), new GLJournalLine("deposit-liability", -amount)],
                new DateTimeOffset(2026, 2, 2, 12, 0, 0, TimeSpan.Zero),
                product, 1, date, Guid.NewGuid(), Guid.NewGuid(), "test-owned-finance-fact");

        var opening = Fact(start, 100m);
        var withdrawal = Fact(new DateOnly(2026, 1, 15), -12.50m);
        var closing = Fact(end, 2.25m);
        var otherProduct = Fact(start, 500m) with { ProductId = Guid.NewGuid() };
        var otherVersion = Fact(start, 400m) with { ProductVersion = 2 };
        GLJournalPosted[] facts =
        [
            opening, withdrawal, closing,
            Fact(start.AddDays(-1), 900m),
            Fact(end.AddDays(1), 800m),
            Fact(null, 700m),
            Fact(start, 600m) with { AccountId = Guid.NewGuid() },
            otherProduct,
            otherVersion
        ];
        foreach (var fact in facts)
            await PostAsync(tenant, fact);
        // Same account/product identifiers in the other physical tenant database must not leak.
        var foreign = Fact(start, 300m);
        await PostAsync(otherTenant, foreign);

        await harness.WaitForFreshTrialBalanceAsync(tenant);
        var firstJournalPosition = (await harness.JournalEventsForAsync(tenant, facts[^1].SourceEventId))
            .Single().Sequence;
        await using (var session = harness.Store.LightweightSession(tenant))
        {
            // Close-gate/receipt behavior is covered through HTTP in FinancePeriodStatementTests.
            session.Events.StartStream<AccountingPeriod>(Guid.NewGuid(),
                new AccountingPeriodClosedEvent(tenant, Guid.NewGuid(), start, end,
                    DateTimeOffset.UtcNow, firstJournalPosition, firstJournalPosition));
            await session.SaveChangesAsync(Cancellation);
        }

        var issue = new IssueStatementV1(tenant, Guid.NewGuid(), statementId, account, product, 1, start, end);
        await harness.Bus.InvokeAsync(issue, ControlDelivery(tenant), Cancellation);
        await WaitForStatementRevisionAsync(harness, tenant, account, statementId, 1);
        var original = await ReadStatementAsync(harness, tenant, account, statementId);
        var firstRevision = Assert.Single(original.Revisions);
        StatementJournalLine[] expected =
        [
            new(opening.SourceEventId, opening.TransactionId, start, currency, "deposit-liability", 100m),
            new(otherProduct.SourceEventId, otherProduct.TransactionId, start, currency, "deposit-liability", 500m),
            new(otherVersion.SourceEventId, otherVersion.TransactionId, start, currency, "deposit-liability", 400m),
            new(withdrawal.SourceEventId, withdrawal.TransactionId, new DateOnly(2026, 1, 15),
                currency, "deposit-liability", -12.50m),
            new(closing.SourceEventId, closing.TransactionId, end, currency, "deposit-liability", 2.25m)
        ];
        Assert.Equal(expected.OrderBy(line => line.BusinessDate).ThenBy(line => line.SourceEventId), firstRevision.Lines);
        Assert.Null(firstRevision.Balances);
        Assert.Equal("Unavailable", firstRevision.BalanceStatus);
        Assert.Equal(firstJournalPosition, firstRevision.EventWatermark);
        Assert.True(firstRevision.ProjectionWatermark >= firstRevision.EventWatermark);
        Assert.Equal(tenant, firstRevision.TenantId);
        Assert.Equal(account, firstRevision.AccountId);
        Assert.Equal(product, firstRevision.ProductId);
        Assert.Equal(1, firstRevision.ProductVersion);
        Assert.Equal(start, firstRevision.PeriodStart);
        Assert.Equal(end, firstRevision.PeriodEnd);
        Assert.Equal(currency, firstRevision.Currency);
        var originalJson = JsonSerializer.Serialize(firstRevision);

        // Stop coordinator reconciliation before controlling individual shards; otherwise
        // it can restart a stopped shard between the stale read and the reissue.
        await harness.Coordinator.PauseAsync();
        var daemon = await harness.DaemonAsync(tenant);
        await daemon.StartAgentAsync(nameof(StatementReadModel) + ":All", Cancellation);
        var beforeLateBalance = await harness.LoadTrialBalanceAsync(tenant);
        var late = Fact(new DateOnly(2026, 1, 20), 1.75m);
        await PostAsync(tenant, late);
        var lateEvent = Assert.Single(await harness.JournalEventsForAsync(tenant, late.SourceEventId));
        Assert.True(lateEvent.Sequence > firstRevision.EventWatermark);
        Assert.True(lateEvent.Timestamp > firstRevision.IssuedAt);
        Assert.True(late.BusinessDate < end);
        // Cross multiple coordinator health checks to verify the paused shard stays stopped.
        await Task.Delay(TimeSpan.FromSeconds(12), Cancellation);
        var staleTrial = await ReadTrialBalanceAsync(harness, tenant);
        Assert.False(staleTrial.IsCurrent);
        Assert.Equal(lateEvent.Sequence, staleTrial.ProjectionTargetPosition);
        Assert.True(staleTrial.ProjectionPosition < staleTrial.ProjectionTargetPosition);
        Assert.Equal(beforeLateBalance.ProjectionPosition,
            (await harness.LoadTrialBalanceAsync(tenant)).ProjectionPosition);

        var reissue = new ReissueStatementV1(tenant, Guid.NewGuid(), statementId, "Late Finance fact reconciliation");
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Bus.InvokeAsync(reissue, ControlDelivery(tenant), Cancellation));
        Assert.Contains("trial balance projection is stale", blocked.Message, StringComparison.Ordinal);
        Assert.Single(await harness.StreamEventsForAsync(tenant, statementId));
        Assert.Equal(originalJson, JsonSerializer.Serialize(
            Assert.Single((await ReadStatementAsync(harness, tenant, account, statementId)).Revisions)));

        await daemon.StartAgentAsync(nameof(TrialBalanceReadModel) + ":All", Cancellation);
        await harness.WaitForFreshTrialBalanceAsync(tenant);
        var recoveredTrial = await ReadTrialBalanceAsync(harness, tenant);
        Assert.True(recoveredTrial.IsCurrent);
        Assert.Equal(lateEvent.Sequence, recoveredTrial.ProjectionTargetPosition);
        Assert.True(recoveredTrial.ProjectionPosition >= lateEvent.Sequence);

        // Stop only the statement shard: issuance can proceed with a fresh trial balance,
        // but the GET must expose the older immutable revision as stale until catch-up.
        await daemon.StopAgentAsync(nameof(StatementReadModel) + ":All");
        await harness.Bus.InvokeAsync(reissue, ControlDelivery(tenant), Cancellation);
        var revisions = (await harness.StreamEventsForAsync(tenant, statementId))
            .OrderBy(item => item.Sequence).ToArray();
        Assert.Equal(2, revisions.Length);
        var secondRevision = Assert.IsType<StatementRevisionIssuedEvent>(revisions[1].Data);
        var staleStatement = await ReadStatementAsync(harness, tenant, account, statementId);
        Assert.False(staleStatement.IsFresh);
        Assert.Equal(1, staleStatement.CurrentRevision);
        Assert.Equal(revisions[0].Sequence, staleStatement.StatementProjectionPosition);
        Assert.Equal(revisions[1].Sequence, staleStatement.ProjectionTargetPosition);
        Assert.True(staleStatement.StatementProjectionWatermark < staleStatement.ProjectionTargetPosition);
        Assert.Equal(originalJson, JsonSerializer.Serialize(Assert.Single(staleStatement.Revisions)));

        var lateLine = new StatementJournalLine(late.SourceEventId, late.TransactionId,
            new DateOnly(2026, 1, 20), currency, "deposit-liability", 1.75m);
        var correctedExpected = expected.Append(lateLine).OrderBy(line => line.BusinessDate)
            .ThenBy(line => line.SourceEventId).ToArray();
        Assert.Equal(correctedExpected, secondRevision.Lines);
        Assert.Null(secondRevision.Balances);
        Assert.Equal(lateEvent.Sequence, secondRevision.EventWatermark);
        Assert.True(secondRevision.ProjectionWatermark >= lateEvent.Sequence);
        Assert.Equal(2, secondRevision.Revision);
        Assert.Equal(1, secondRevision.ReplacesRevision);
        Assert.Equal(reissue.Reason, secondRevision.CorrectionReason);

        await daemon.StartAgentAsync(nameof(StatementReadModel) + ":All", Cancellation);
        await WaitForStatementRevisionAsync(harness, tenant, account, statementId, 2);
        var recoveredStatement = await ReadStatementAsync(harness, tenant, account, statementId);
        Assert.Equal(revisions[1].Sequence, recoveredStatement.StatementProjectionPosition);
        Assert.Equal(revisions[1].Sequence, recoveredStatement.ProjectionTargetPosition);
        Assert.True(recoveredStatement.StatementProjectionWatermark >= revisions[1].Sequence);
        Assert.True(recoveredStatement.EventStorePosition >= revisions[1].Sequence);
        Assert.Equal(originalJson, JsonSerializer.Serialize(recoveredStatement.Revisions[0]));
        Assert.Equal(correctedExpected, recoveredStatement.Revisions[1].Lines);
        Assert.Equal(2, (await harness.StreamEventsForAsync(tenant, statementId)).Length);
        foreach (var fact in facts.Append(late))
            Assert.Equal(fact.SourceEventId,
                Assert.Single(await harness.JournalEventsForAsync(tenant, fact.SourceEventId)).Data.SourceEventId);
        Assert.Empty(await harness.JournalEventsForAsync(tenant, foreign.SourceEventId));
        Assert.Null(await harness.LoadStatementAsync(otherTenant, statementId));
        Assert.Single(await harness.JournalEventsForAsync(otherTenant, foreign.SourceEventId));

        async Task PostAsync(string bank, GLJournalPosted fact) =>
            await harness.Bus.InvokeAsync(new JournalPostingProbe(bank, fact),
                new DeliveryOptions { TenantId = bank }, Cancellation);
    }

    private static DeliveryOptions ControlDelivery(string tenant) => new()
    {
        TenantId = tenant,
        Headers =
        {
            ["authenticated_service_id"] = "finance-service",
            ["actor_kind"] = "human",
            ["actor"] = "e6-statement-test",
            ["actor_id"] = "e6-statement-test",
            ["issuer"] = BankTenantRegistry.DevelopmentBanks.Single(bank => bank.TenantId == tenant).Issuer,
            ["tenant_id"] = tenant,
            ["publisher"] = "CoreBanking.Finance.Service"
        }
    };

    private static DefaultHttpContext AuditorContext(string tenant) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "e6-statement-test"),
            new Claim("sub", "e6-statement-test"),
            new Claim("iss", BankTenantRegistry.DevelopmentBanks.Single(bank => bank.TenantId == tenant).Issuer),
            new Claim("tenant_id", tenant)
        ], "test-owned-principal"))
    };

    private static async Task<GetStatementResponse> ReadStatementAsync(
        FinanceTestHarness harness, string tenant, Guid account, Guid statementId)
    {
        var result = await GetStatementEndpoint.Get(account, statementId, AuditorContext(tenant),
            new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks), harness.Store, TimeProvider.System, Cancellation);
        return Assert.IsType<GetStatementResponse>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
    }

    private static async Task<GetTrialBalanceResponse> ReadTrialBalanceAsync(FinanceTestHarness harness, string tenant)
    {
        var result = await GetTrialBalanceEndpoint.Get(AuditorContext(tenant),
            new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks), harness.Store, TimeProvider.System, Cancellation);
        return Assert.IsType<GetTrialBalanceResponse>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
    }

    private static Task WaitForStatementRevisionAsync(
        FinanceTestHarness harness, string tenant, Guid account, Guid statementId, int revision) =>
        DurabilityProbe.UntilAsync(async () =>
        {
            if (await harness.LoadStatementAsync(tenant, statementId) is null) return false;
            var response = await ReadStatementAsync(harness, tenant, account, statementId);
            return response.IsFresh && response.CurrentRevision == revision;
        }, $"Finance statement revision {revision} to catch up for {tenant}");
}
