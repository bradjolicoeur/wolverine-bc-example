using CoreBanking.Accounts.Api;
using Xunit;

namespace CoreBanking.Tests;

public sealed class DepositAccountInvariantTests
{
    [Fact]
    public void TransactionAndHoldFactsKeepBalancesAndAvailableFundsConsistent()
    {
        var account = OpenAccount(100m);
        var laterDate = SyntheticTestData.BusinessDate.AddDays(1);
        var holdId = SyntheticTestData.IdFor("deposit-domain/hold");

        account.Apply(new AccountDepositPosted(
            SyntheticTestData.IdFor("deposit-domain/deposit"),
            SyntheticTestData.IdFor("deposit-domain/deposit-source"),
            "deposit-domain-deposit",
            50m,
            "USD",
            laterDate,
            SyntheticTestData.EventTime.AddMinutes(1)));
        account.Apply(new AccountWithdrawalPosted(
            SyntheticTestData.IdFor("deposit-domain/withdrawal"),
            SyntheticTestData.IdFor("deposit-domain/withdrawal-source"),
            "deposit-domain-withdrawal",
            40m,
            "USD",
            laterDate,
            SyntheticTestData.EventTime.AddMinutes(2)));
        account.Apply(new AccountFundsHoldPlaced(
            SyntheticTestData.IdFor("deposit-domain/hold-transaction"),
            SyntheticTestData.IdFor("deposit-domain/hold-source"),
            "deposit-domain-hold",
            holdId,
            30m,
            "USD",
            laterDate,
            SyntheticTestData.EventTime.AddMinutes(3)));

        Assert.Equal(110m, account.CurrentBalance);
        Assert.Equal(30m, account.HeldAmount);
        Assert.Equal(80m, account.AvailableBalance);
        Assert.Equal(laterDate, account.LatestBusinessDate);

        account.Apply(new AccountFundsHoldReleased(
            SyntheticTestData.IdFor("deposit-domain/release-transaction"),
            SyntheticTestData.IdFor("deposit-domain/release-source"),
            "deposit-domain-release",
            holdId,
            30m,
            "USD",
            laterDate,
            SyntheticTestData.EventTime.AddMinutes(4)));

        Assert.Equal(110m, account.CurrentBalance);
        Assert.Equal(0m, account.HeldAmount);
        Assert.Equal(110m, account.AvailableBalance);
        Assert.Empty(account.Holds);
    }

    [Fact]
    public void LifecycleFactsApplyFreezeUnfreezeDormancyReactivationAndClosure()
    {
        var account = OpenAccount(0m);
        var date = SyntheticTestData.BusinessDate;

        account.Apply(new AccountFrozen("freeze", "synthetic-review", date, SyntheticTestData.EventTime));
        Assert.Equal("Frozen", account.Status);

        account.Apply(new AccountUnfrozen("unfreeze", "synthetic-cleared", date, SyntheticTestData.EventTime.AddMinutes(1)));
        Assert.Equal("Open", account.Status);

        account.Apply(new AccountMarkedDormant("dormant", "synthetic-inactive", date, SyntheticTestData.EventTime.AddMinutes(2)));
        Assert.Equal("Dormant", account.Status);

        account.Apply(new AccountReactivated("reactivate", "synthetic-request", date, SyntheticTestData.EventTime.AddMinutes(3)));
        Assert.Equal("Open", account.Status);

        account.Apply(new AccountClosed("close", "synthetic-request", date, SyntheticTestData.EventTime.AddMinutes(4)));
        Assert.Equal("Closed", account.Status);
        Assert.Equal(0m, account.CurrentBalance);
        Assert.Equal(0m, account.HeldAmount);
    }

    [Fact]
    public void CapitalizationAboveAccruedInterestThrowsWithoutMutatingTheAccount()
    {
        var account = OpenAccount(100m);
        account.AccruedInterest = 10m;
        var originalBusinessDate = account.LatestBusinessDate;
        var invalidCapitalization = new AccountAccrualPosted(
            SyntheticTestData.IdFor("deposit-domain/invalid-capitalization"),
            SyntheticTestData.IdFor("deposit-domain/invalid-capitalization-source"),
            SyntheticTestData.IdFor("deposit-domain/product"),
            1,
            "invalid-capitalization",
            "invalid-capitalization-run",
            "InterestCapitalized",
            null,
            11m,
            "USD",
            SyntheticTestData.BusinessDate.AddDays(1),
            100m,
            "Actual365",
            "ToEven",
            1,
            SyntheticTestData.EventTime,
            1,
            SyntheticTestData.EventTime.AddMinutes(1));

        Assert.Throws<InvalidOperationException>(() => account.Apply(invalidCapitalization));

        Assert.Equal(100m, account.CurrentBalance);
        Assert.Equal(10m, account.AccruedInterest);
        Assert.Equal(originalBusinessDate, account.LatestBusinessDate);
    }

    private static DepositAccount OpenAccount(decimal openingAmount)
    {
        var account = new DepositAccount
        {
            Id = SyntheticTestData.IdFor($"deposit-domain/account/{openingAmount}"),
        };
        account.Apply(new AccountOpened(
            openingAmount,
            "USD",
            SyntheticTestData.EventTime,
            SyntheticTestData.IdFor("deposit-domain/party").ToString("D"),
            new AccountProductTerms(
                SyntheticTestData.IdFor("deposit-domain/product"),
                1,
                SyntheticTestData.BusinessDate,
                "USD",
                0.01m,
                [],
                "Actual365",
                "ToEven"),
            SyntheticTestData.BusinessDate));
        return account;
    }
}
