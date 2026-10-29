using CoreBanking.Finance.Service;
using Xunit;

namespace CoreBanking.Tests;

public sealed class GLJournalInvariantTests
{
    private static readonly Guid AccountId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid SourceEventId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid JournalId = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset PostedAt = new(2026, 2, 3, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("USD")]
    [InlineData("CAD")]
    [InlineData("EUR")]
    public void SupportedCurrencyJournalPreservesBalancedLinesAndSourceMetadata(string currency)
    {
        var posted = ValidJournal() with { Currency = currency };
        var journal = new GLJournalTransaction { Id = JournalId };

        GLJournalTransaction.ValidateForPosting(posted);
        journal.Apply(posted);

        Assert.Equal(JournalId, journal.Id);
        AssertMatches(posted, journal);
        Assert.Equal(0m, journal.Lines.Sum(line => line.Amount));
        Assert.Equal(new DateOnly(2026, 1, 15), journal.BusinessDate);
        Assert.True(journal.SourceEventTimestamp < journal.PostedAt);
    }

    [Theory]
    [InlineData("missing-account")]
    [InlineData("missing-timestamp")]
    [InlineData("unsupported-currency")]
    [InlineData("lowercase-currency")]
    [InlineData("missing-currency")]
    [InlineData("null-lines")]
    [InlineData("empty-lines")]
    [InlineData("single-balanced-line")]
    [InlineData("null-line")]
    [InlineData("null-ledger-account")]
    [InlineData("empty-ledger-account")]
    [InlineData("whitespace-ledger-account")]
    [InlineData("sub-cent-amounts")]
    [InlineData("unbalanced-lines")]
    public void InvalidJournalIsRejectedForPostingAndReplayWithoutChangingExistingState(string failure)
    {
        var previous = ValidJournal();
        var expected = previous with { Lines = previous.Lines.ToArray() };
        var journal = new GLJournalTransaction { Id = JournalId };
        journal.Apply(previous);
        var candidate = previous with
        {
            AccountId = Guid.Parse("10000000-0000-0000-0000-000000000002"),
            SourceEventId = Guid.Parse("20000000-0000-0000-0000-000000000002"),
            Currency = "CAD",
            PostedAt = PostedAt.AddDays(1),
            BusinessDate = new DateOnly(2026, 1, 16)
        };
        var invalid = failure switch
        {
            "missing-account" => candidate with { AccountId = Guid.Empty },
            "missing-timestamp" => candidate with { PostedAt = default },
            "unsupported-currency" => candidate with { Currency = "GBP" },
            "lowercase-currency" => candidate with { Currency = "usd" },
            "missing-currency" => candidate with { Currency = null! },
            "null-lines" => candidate with { Lines = null! },
            "empty-lines" => candidate with { Lines = [] },
            "single-balanced-line" => candidate with { Lines = [new("synthetic-cash", 0m)] },
            "null-line" => candidate with { Lines = [null!, new("deposit-liability", 0m)] },
            "null-ledger-account" => candidate with
            {
                Lines = [new(null!, 100m), new("deposit-liability", -100m)]
            },
            "empty-ledger-account" => candidate with
            {
                Lines = [new("", 100m), new("deposit-liability", -100m)]
            },
            "whitespace-ledger-account" => candidate with
            {
                Lines = [new(" \t", 100m), new("deposit-liability", -100m)]
            },
            "sub-cent-amounts" => candidate with
            {
                Lines = [new("synthetic-cash", 100.004m), new("deposit-liability", -100.004m)]
            },
            "unbalanced-lines" => candidate with
            {
                Lines = [new("synthetic-cash", 100m), new("deposit-liability", -99.99m)]
            },
            _ => throw new ArgumentOutOfRangeException(nameof(failure))
        };

        Assert.Throws<InvalidOperationException>(() => GLJournalTransaction.ValidateForPosting(invalid));
        Assert.Throws<InvalidOperationException>(() => journal.Apply(invalid));

        Assert.Equal(JournalId, journal.Id);
        AssertMatches(expected, journal);
    }

    [Fact]
    public void NewPostingRequiresSourceIdentityButLegacyReplayUsesAccountIdentity()
    {
        var legacy = ValidJournal() with { SourceEventId = Guid.Empty };
        var journal = new GLJournalTransaction();

        Assert.Throws<InvalidOperationException>(() => GLJournalTransaction.ValidateForPosting(legacy));
        journal.Apply(legacy);

        AssertMatches(legacy with { SourceEventId = legacy.AccountId }, journal);
    }

    private static GLJournalPosted ValidJournal() => new(
        AccountId, "USD",
        [new("synthetic-cash", 125.25m), new("deposit-liability", -100m), new("fee-income", -25.25m)],
        PostedAt,
        ProductId: Guid.Parse("40000000-0000-0000-0000-000000000001"),
        ProductVersion: 2,
        BusinessDate: new DateOnly(2026, 1, 15),
        SourceEventId: SourceEventId,
        TransactionId: Guid.Parse("50000000-0000-0000-0000-000000000001"),
        SourceFactType: "Deposit",
        OperationKey: "synthetic-journal-operation",
        SourceEventTimestamp: PostedAt.AddMinutes(-5),
        SourceStreamVersion: 7);

    private static void AssertMatches(GLJournalPosted expected, GLJournalTransaction actual)
    {
        Assert.Equal(expected.AccountId, actual.AccountId);
        Assert.Equal(expected.SourceEventId, actual.SourceEventId);
        Assert.Equal(expected.TransactionId, actual.TransactionId);
        Assert.Equal(expected.SourceFactType, actual.SourceFactType);
        Assert.Equal(expected.OperationKey, actual.OperationKey);
        Assert.Equal(expected.SourceEventTimestamp, actual.SourceEventTimestamp);
        Assert.Equal(expected.SourceStreamVersion, actual.SourceStreamVersion);
        Assert.Equal(expected.Currency, actual.Currency);
        Assert.Equal(expected.Lines, actual.Lines);
        Assert.Equal(expected.PostedAt, actual.PostedAt);
        Assert.Equal(expected.ProductId, actual.ProductId);
        Assert.Equal(expected.ProductVersion, actual.ProductVersion);
        Assert.Equal(expected.BusinessDate, actual.BusinessDate);
    }
}
