using CoreBanking.Accruals.Service;
using Xunit;

namespace CoreBanking.Tests;

public sealed class AccrualDomainInvariantTests
{
    private static readonly DateOnly LeapDay = new(2024, 2, 29);
    private static readonly DateOnly DayAfterLeapDay = LeapDay.AddDays(1);

    [Theory]
    [InlineData("Actual365", "ToEven", 0.00)]
    [InlineData("Actual365", "AwayFromZero", 0.01)]
    [InlineData("Actual360", "ToEven", 0.01)]
    [InlineData("Actual360", "AwayFromZero", 0.01)]
    public void InterestCalculationUsesConfiguredDayCountAndMidpointRounding(
        string dayCount, string rounding, decimal expected) =>
        Assert.Equal(expected, AccrualCalculation.CalculateInterest(1.825m, 1m, dayCount, rounding));

    [Theory]
    [InlineData("ToEven", 2.34)]
    [InlineData("AwayFromZero", 2.35)]
    public void FeeCalculationUsesConfiguredRounding(string rounding, decimal expected) =>
        Assert.Equal(expected, AccrualCalculation.RoundFeeAmount(2.345m, rounding));

    [Theory]
    [InlineData(0, 0.05)]
    [InlineData(100, 0)]
    [InlineData(-1, 0.05)]
    public void NonPositiveInterestBasisOrRateProducesNoInterest(decimal basis, decimal annualRate) =>
        Assert.Equal(0m, AccrualCalculation.CalculateInterest(basis, annualRate, "Actual365", "ToEven"));

    [Fact]
    public void AccountSnapshotUsesBusinessDateForBalanceAndLatestInputSelection()
    {
        var depositId = SyntheticTestData.IdFor("accrual-snapshot/deposit");
        var feeId = SyntheticTestData.IdFor("accrual-snapshot/fee");
        var withdrawalId = SyntheticTestData.IdFor("accrual-snapshot/withdrawal");
        var capitalizationId = SyntheticTestData.IdFor("accrual-snapshot/capitalization");
        var earlierVersionId = SyntheticTestData.IdFor("accrual-snapshot/input-v1");
        var laterVersionEarlierTimeId = SyntheticTestData.IdFor("accrual-snapshot/input-v2");
        var latestInputId = SyntheticTestData.IdFor("accrual-snapshot/input-v3");
        var snapshot = new AccrualAccountSnapshot
        {
            Id = SyntheticTestData.IdFor("accrual-snapshot/account"),
            TenantId = SyntheticTestData.DemoBankTenant,
            OpeningBalance = 100m,
            OpeningBusinessDate = LeapDay,
            OpenedAt = SyntheticTestData.EventTime,
            OpeningStreamVersion = 1,
            Currency = "USD",
            Transactions =
            [
                Transaction(depositId, "Deposit", 25m, LeapDay, 2, SyntheticTestData.EventTime),
                Transaction(feeId, "FeeAssessed", 2m, LeapDay, 3, SyntheticTestData.EventTime.AddMinutes(1)),
                Transaction(withdrawalId, "Withdrawal", 10m, DayAfterLeapDay, 4, SyntheticTestData.EventTime.AddMinutes(2)),
                Transaction(capitalizationId, "InterestCapitalized", 1m, DayAfterLeapDay, 5, SyntheticTestData.EventTime.AddMinutes(3)),
                Transaction(earlierVersionId, "Deposit", 0m, DayAfterLeapDay, 6, SyntheticTestData.EventTime.AddMinutes(4)),
                Transaction(laterVersionEarlierTimeId, "Deposit", 0m, DayAfterLeapDay, 7, SyntheticTestData.EventTime.AddMinutes(5)),
                Transaction(latestInputId, "Deposit", 0m, DayAfterLeapDay, 7, SyntheticTestData.EventTime.AddMinutes(6))
            ]
        };

        Assert.Equal(0m, snapshot.BalanceAsOf(LeapDay.AddDays(-1)));
        Assert.Equal(123m, snapshot.BalanceAsOf(LeapDay));
        Assert.Equal(114m, snapshot.BalanceAsOf(DayAfterLeapDay));
        Assert.Equal(LeapDay, snapshot.LatestInputAsOf(LeapDay)?.BusinessDate);
        Assert.Equal(latestInputId, snapshot.LatestInputAsOf(DayAfterLeapDay)?.SourceEventId);
        Assert.True(snapshot.HasSourceEvent(feeId));
        Assert.False(snapshot.HasSourceEvent(SyntheticTestData.IdFor("accrual-snapshot/unknown")));
    }

    [Fact]
    public void DailyBatchAppliesCalculationCheckpointAcknowledgementAndCompletionFacts()
    {
        var batchId = SyntheticTestData.IdFor("accrual-batch/batch");
        var productId = SyntheticTestData.IdFor("accrual-batch/product");
        var accountId = SyntheticTestData.IdFor("accrual-batch/account");
        var interestSourceId = SyntheticTestData.IdFor("accrual-batch/interest");
        var feeSourceId = SyntheticTestData.IdFor("accrual-batch/fee");
        var batch = new AccrualBatch();

        batch.Apply(new AccrualBatchStarted(
            SyntheticTestData.DemoBankTenant,
            batchId,
            SyntheticTestData.IdFor("accrual-batch/correlation"),
            productId,
            2,
            LeapDay,
            "Daily",
            "synthetic-run-key",
            "America/New_York",
            1,
            SyntheticTestData.EventTime)
        {
            Currency = "USD"
        });
        batch.Apply(new AccrualCalculated(
            accountId, productId, 2, interestSourceId, "synthetic-interest-operation",
            "InterestAccrued", null, LeapDay, 100m, "USD", 0.01m, "Actual365", "ToEven",
            1, SyntheticTestData.EventTime, 3));
        batch.Apply(new AccrualCalculated(
            accountId, productId, 2, feeSourceId, "synthetic-fee-operation",
            "FeeAssessed", "monthly", LeapDay, 100m, "USD", 1.25m, "Actual365", "ToEven",
            1, SyntheticTestData.EventTime, 3));
        batch.Apply(new AccrualBatchCompleted(batchId, SyntheticTestData.EventTime.AddMinutes(1), 2)
        {
            AccountsProcessed = 1
        });
        var acknowledgement = new AccrualPostingAcknowledged(
            accountId, interestSourceId, SyntheticTestData.EventTime.AddMinutes(2));
        batch.Apply(acknowledgement);
        batch.Apply(acknowledgement);
        batch.Apply(new AccrualBatchPosted(SyntheticTestData.EventTime.AddMinutes(3)));
        var completionId = SyntheticTestData.IdFor("accrual-batch/completion");
        batch.Apply(new DailyAccrualCompletionPublished(
            completionId, SyntheticTestData.EventTime.AddMinutes(4)));

        Assert.Equal(batchId, batch.Id);
        Assert.Equal(productId, batch.ProductId);
        Assert.Equal(2, batch.ProductVersion);
        Assert.Equal(LeapDay, batch.BusinessDate);
        Assert.Equal("USD", batch.Currency);
        Assert.Equal(2, batch.Results.Count);
        Assert.Equal(0.01m, batch.Results[0].Amount);
        Assert.Equal(1.25m, batch.Results[1].Amount);
        Assert.True(batch.Completed);
        Assert.Equal(1, batch.AccountsProcessed);
        Assert.Equal([interestSourceId], batch.AcknowledgedSourceEventIds);
        Assert.True(batch.Posted);
        Assert.True(batch.CompletionPublished);
        Assert.Equal(completionId, batch.CompletionId);
    }

    [Fact]
    public void CapitalizationBatchAppliesCheckpointAndDeduplicatesApplicationReplay()
    {
        var batchId = SyntheticTestData.IdFor("capitalization-batch/batch");
        var accountId = SyntheticTestData.IdFor("capitalization-batch/account");
        var productId = SyntheticTestData.IdFor("capitalization-batch/product");
        var sourceEventId = SyntheticTestData.IdFor("capitalization-batch/source");
        var runKey = "synthetic-capitalization-run";
        var batch = new CapitalizationBatch();

        batch.Apply(new CapitalizationBatchStarted(
            SyntheticTestData.DemoBankTenant,
            batchId,
            SyntheticTestData.IdFor("capitalization-batch/correlation"),
            LeapDay,
            runKey,
            "America/New_York",
            1,
            SyntheticTestData.EventTime));
        batch.Apply(new CapitalizationRequested(
            SyntheticTestData.DemoBankTenant,
            accountId,
            productId,
            1,
            sourceEventId,
            "synthetic-capitalization-operation",
            runKey,
            LeapDay,
            0.25m,
            "USD",
            1,
            100m,
            "Actual365",
            "ToEven",
            SyntheticTestData.EventTime,
            4,
            SyntheticTestData.EventTime));
        batch.Apply(new CapitalizationRequestsCheckpointed(
            batchId, SyntheticTestData.EventTime.AddMinutes(1), 1)
        {
            Currencies = ["USD", "CAD", "EUR"]
        });
        var applied = new CapitalizationApplied(
            accountId, sourceEventId, SyntheticTestData.EventTime.AddMinutes(2));
        batch.Apply(applied);
        batch.Apply(applied);
        batch.Apply(new CapitalizationBatchApplied(SyntheticTestData.EventTime.AddMinutes(3)));
        var completionId = SyntheticTestData.IdFor("capitalization-batch/completion");
        batch.Apply(new PeriodCapitalizationCompletionPublished(
            completionId, SyntheticTestData.EventTime.AddMinutes(4)));

        Assert.Equal(batchId, batch.Id);
        Assert.Equal(SyntheticTestData.DemoBankTenant, batch.TenantId);
        Assert.Equal(LeapDay, batch.BusinessDate);
        Assert.Equal(runKey, batch.RunKey);
        Assert.Single(batch.Requests);
        Assert.True(batch.RequestsCheckpointed);
        Assert.Equal(["USD", "CAD", "EUR"], batch.Currencies);
        Assert.Equal([sourceEventId], batch.AppliedSourceEventIds);
        Assert.True(batch.Applied);
        Assert.True(batch.CompletionPublished);
        Assert.Equal(completionId, batch.CompletionId);
    }

    private static AccrualAccountTransaction Transaction(
        Guid sourceEventId,
        string transactionType,
        decimal amount,
        DateOnly businessDate,
        long streamVersion,
        DateTimeOffset sourceEventTimestamp) =>
        new(sourceEventId, transactionType, amount, "USD", businessDate, sourceEventTimestamp, streamVersion);
}
