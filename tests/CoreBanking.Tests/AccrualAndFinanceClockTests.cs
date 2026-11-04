using CoreBanking.Accruals.Service.Features;
using CoreBanking.Finance.Service;
using Xunit;

namespace CoreBanking.Tests;

public sealed class AccrualAndFinanceClockTests
{
    [Fact]
    public void ScheduledBusinessDateAndRunKeyUseBankLocalOccurrence()
    {
        var occurrence = new DateTimeOffset(2024, 3, 1, 4, 30, 0, TimeSpan.Zero);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        var scheduled = ScheduledBankDay.For("demobank", occurrence, zone, "Daily");

        Assert.Equal(new DateOnly(2024, 2, 29), scheduled.BusinessDate);
        Assert.Equal("demobank:2024-02-29:Daily:calc-v1", scheduled.RunKey);
        Assert.Equal(scheduled, ScheduledBankDay.For("demobank", occurrence, zone, "Daily"));
    }

    [Fact]
    public void StatementRevisionFactoryUsesInjectedUtcTimeAndPreservesEarlierRevision()
    {
        var periodStart = new DateOnly(2026, 1, 1);
        var periodEnd = new DateOnly(2026, 1, 31);
        var statementId = SyntheticTestData.IdFor("statement-revision/statement");
        var accountId = SyntheticTestData.IdFor("statement-revision/account");
        var productId = SyntheticTestData.IdFor("statement-revision/product");
        var openingEventId = SyntheticTestData.IdFor("statement-revision/opening-event");
        var lateEventId = SyntheticTestData.IdFor("statement-revision/late-event");
        var originalLine = new StatementJournalLine(
            openingEventId, null, periodStart, "USD", "deposit-liability", 100m);
        var lateLine = new StatementJournalLine(
            lateEventId, null, new DateOnly(2026, 1, 15), "USD", "deposit-liability", 10m);
        var originalClock = new ManualTimeProvider(new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero));
        var originalSnapshot = new StatementSnapshot(20, 20, "USD", [originalLine], new(0, 100));
        var original = StatementIssuance.CreateRevisionEvent(
            "demobank", statementId, accountId, productId, 1, "USD", periodStart, periodEnd,
            1, null, null, originalSnapshot, originalClock);
        var artifact = new StatementArtifact();
        artifact.Apply(original);

        var lateJournal = new GLJournalPosted(
            accountId, "USD",
            [new GLJournalLine("synthetic-cash", 10m), new GLJournalLine("deposit-liability", -10m)],
            new DateTimeOffset(2026, 2, 3, 8, 0, 0, TimeSpan.Zero),
            productId, 1, lateLine.BusinessDate, lateEventId);
        GLJournalTransaction.ValidateForPosting(lateJournal);
        Assert.Equal(lateLine.BusinessDate, lateJournal.BusinessDate);

        var correctionClock = new ManualTimeProvider(new DateTimeOffset(2026, 2, 4, 9, 30, 0, TimeSpan.Zero));
        var correctedSnapshot = new StatementSnapshot(22, 22, "USD", [originalLine, lateLine], new(0, 110));
        var correction = StatementIssuance.CreateRevisionEvent(
            "demobank", statementId, accountId, productId, 1, "USD", periodStart, periodEnd,
            2, 1, "Late source fact posted after period close", correctedSnapshot, correctionClock);
        artifact.Apply(correction);

        Assert.Equal(new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero), original.IssuedAt);
        Assert.Equal(new DateTimeOffset(2026, 2, 4, 9, 30, 0, TimeSpan.Zero), correction.IssuedAt);
        Assert.Equal(20, artifact.Revisions[0].EventWatermark);
        Assert.Single(artifact.Revisions[0].Lines);
        Assert.Equal(22, artifact.Revisions[1].EventWatermark);
        Assert.Contains(artifact.Revisions[1].Lines, line => line.SourceEventId == lateEventId);
        Assert.Equal("Late source fact posted after period close", artifact.Revisions[1].CorrectionReason);
        Assert.Equal(2, artifact.CurrentRevision);
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
