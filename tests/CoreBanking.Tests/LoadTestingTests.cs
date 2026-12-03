using CoreBanking.LoadTests.Controller;
using Xunit;

namespace CoreBanking.Tests;

public sealed class LoadTestingTests
{
    private static K6Dispatch CreateDispatch() => new(() =>
        new Dictionary<string, string> { ["Teller"] = "synthetic-teller", ["Operations"] = "synthetic-ops" });

    [Fact]
    public void K6MustBeReadyAndAUserMustStartABoundedRunBeforeWorkCanBeClaimed()
    {
        var dispatch = CreateDispatch();

        Assert.False(dispatch.Start(new("execution", LoadTestLauncher.Eod, 1, 1, "demobank", null, null, null)));
        Assert.Null(dispatch.Claim());
        Assert.Equal(1, dispatch.ConnectedWorkers);
        Assert.True(dispatch.Start(new("execution", LoadTestLauncher.Eod, 2, 1, "demobank", null, null, null)));
        Assert.NotNull(dispatch.Claim());
    }

    [Fact]
    public void K6DispatchHonorsConcurrencyAndCountsCompletedOperations()
    {
        var dispatch = CreateDispatch();
        dispatch.Claim();
        Assert.True(dispatch.Start(new("execution", LoadTestLauncher.Eod, 3, 2, "demobank", null, null, null)));

        var first = Assert.IsType<K6WorkItem>(dispatch.Claim());
        var second = Assert.IsType<K6WorkItem>(dispatch.Claim());
        Assert.Null(dispatch.Claim());
        Assert.Equal("eod", first.Workload);
        Assert.Equal("synthetic-ops", first.OperationsToken);
        Assert.True(dispatch.Complete(Completion(first)));

        var third = Assert.IsType<K6WorkItem>(dispatch.Claim());
        Assert.False(dispatch.Complete(Completion(third) with { IdempotencyKey = "load-v1:k6:forged" }));
        Assert.True(dispatch.Complete(Completion(second)));
        Assert.True(dispatch.Complete(Completion(third)));
        Assert.False(dispatch.IsRunning);
        Assert.Equal(new LoadTestProgress("execution", LoadTestLauncher.Eod, 3, 3, 0), dispatch.Progress);
    }

    [Fact]
    public void DepositClaimsRotateOnlyThroughThePreparedAccountPool()
    {
        var dispatch = CreateDispatch();
        dispatch.Claim();
        var accountIds = string.Join(",", Enumerable.Range(1, 3).Select(_ => Guid.NewGuid().ToString("D")));
        Assert.True(dispatch.Start(new("execution", LoadTestLauncher.Deposit, 4, 4, "demobank",
            accountIds, "1.25", "2026-01-02")));

        var claims = Enumerable.Range(0, 4).Select(_ => Assert.IsType<K6WorkItem>(dispatch.Claim())).ToArray();
        Assert.Equal(accountIds.Split(',').Concat(accountIds.Split(',')[..1]), claims.Select(item => item.AccountId));
        Assert.All(claims, item =>
        {
            Assert.Equal("1.25", item.Amount);
            Assert.Equal("2026-01-02", item.BusinessDate);
            Assert.Equal("synthetic-teller", item.TellerToken);
        });
    }

    private static K6Completion Completion(K6WorkItem item) =>
        new(item.ExecutionId, item.OperationId, item.Workload, item.Tenant, item.IdempotencyKey,
            item.OperationId, item.AccountId, true, null, [new("audit_persisted", item.OperationId, null, null)]);
}
