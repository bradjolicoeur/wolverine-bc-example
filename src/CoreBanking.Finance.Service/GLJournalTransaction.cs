namespace CoreBanking.Finance.Service;

public record GLJournalLine(string Account, decimal Amount);
public record GLJournalPosted(Guid AccountId, string Currency, GLJournalLine[] Lines, DateTimeOffset PostedAt);

public class GLJournalTransaction
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Currency { get; set; } = "USD";
    public GLJournalLine[] Lines { get; set; } = [];
    public DateTimeOffset PostedAt { get; set; }

    public void Apply(GLJournalPosted posted)
    {
        if (posted.Lines.Length != 2 || posted.Lines.Sum(x => x.Amount) != 0)
            throw new InvalidOperationException("A synthetic initial journal requires two balanced lines.");
        AccountId = posted.AccountId;
        Currency = posted.Currency;
        Lines = posted.Lines;
        PostedAt = posted.PostedAt;
    }
}
