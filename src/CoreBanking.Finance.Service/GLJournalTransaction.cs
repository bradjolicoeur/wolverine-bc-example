namespace CoreBanking.Finance.Service;

public record GLJournalLine(string Account, decimal Amount);
public record GLJournalPosted(
    Guid AccountId,
    string Currency,
    GLJournalLine[] Lines,
    DateTimeOffset PostedAt,
    Guid? ProductId = null,
    int? ProductVersion = null,
    DateOnly? BusinessDate = null);

public class GLJournalTransaction
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Currency { get; set; } = "USD";
    public GLJournalLine[] Lines { get; set; } = [];
    public DateTimeOffset PostedAt { get; set; }
    public Guid? ProductId { get; set; }
    public int? ProductVersion { get; set; }
    public DateOnly? BusinessDate { get; set; }

    public void Apply(GLJournalPosted posted)
    {
        if (posted.Lines.Length != 2 || posted.Lines.Sum(x => x.Amount) != 0)
            throw new InvalidOperationException("A synthetic initial journal requires two balanced lines.");
        AccountId = posted.AccountId;
        Currency = posted.Currency;
        Lines = posted.Lines;
        PostedAt = posted.PostedAt;
        ProductId = posted.ProductId;
        ProductVersion = posted.ProductVersion;
        BusinessDate = posted.BusinessDate;
    }
}
