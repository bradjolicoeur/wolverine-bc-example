namespace CoreBanking.Finance.Service;

public record GLJournalLine(string Account, decimal Amount);
public record GLJournalPosted(
    Guid AccountId,
    string Currency,
    GLJournalLine[] Lines,
    DateTimeOffset PostedAt,
    Guid? ProductId = null,
    int? ProductVersion = null,
    DateOnly? BusinessDate = null,
    Guid SourceEventId = default,
    Guid? TransactionId = null,
    string? SourceFactType = null,
    string? OperationKey = null,
    DateTimeOffset? SourceEventTimestamp = null,
    long? SourceStreamVersion = null)
{
    public string? SourceFactFingerprint { get; init; }
}

public class GLJournalTransaction
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid SourceEventId { get; set; }
    public Guid? TransactionId { get; set; }
    public string? SourceFactType { get; set; }
    public string? OperationKey { get; set; }
    public DateTimeOffset? SourceEventTimestamp { get; set; }
    public long? SourceStreamVersion { get; set; }
    public string? SourceFactFingerprint { get; set; }
    public string Currency { get; set; } = "USD";
    public GLJournalLine[] Lines { get; set; } = [];
    public DateTimeOffset PostedAt { get; set; }
    public Guid? ProductId { get; set; }
    public int? ProductVersion { get; set; }
    public DateOnly? BusinessDate { get; set; }

    public void Apply(GLJournalPosted posted)
    {
        Validate(posted, requireSourceEventId: false);
        AccountId = posted.AccountId;
        SourceEventId = posted.SourceEventId == Guid.Empty ? posted.AccountId : posted.SourceEventId;
        TransactionId = posted.TransactionId;
        SourceFactType = posted.SourceFactType;
        OperationKey = posted.OperationKey;
        SourceEventTimestamp = posted.SourceEventTimestamp;
        SourceStreamVersion = posted.SourceStreamVersion;
        SourceFactFingerprint = posted.SourceFactFingerprint;
        Currency = posted.Currency;
        Lines = posted.Lines;
        PostedAt = posted.PostedAt;
        ProductId = posted.ProductId;
        ProductVersion = posted.ProductVersion;
        BusinessDate = posted.BusinessDate;
    }

    public static void ValidateForPosting(GLJournalPosted posted) => Validate(posted, requireSourceEventId: true);

    private static void Validate(GLJournalPosted posted, bool requireSourceEventId)
    {
        if (posted.AccountId == Guid.Empty ||
            requireSourceEventId && posted.SourceEventId == Guid.Empty ||
            posted.Currency is not ("USD" or "CAD" or "EUR") ||
            posted.PostedAt == default ||
            posted.Lines is null || posted.Lines.Length < 2 ||
            posted.Lines.Any(line => line is null || string.IsNullOrWhiteSpace(line.Account) ||
                                     decimal.Round(line.Amount, 2) != line.Amount) ||
            posted.Lines.Sum(line => line.Amount) != 0)
            throw new InvalidOperationException("A GL journal must contain valid lines balanced to zero in one supported currency.");
    }
}
