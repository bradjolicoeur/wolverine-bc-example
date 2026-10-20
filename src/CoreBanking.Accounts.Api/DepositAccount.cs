namespace CoreBanking.Accounts.Api;

public record AccountOpened(decimal OpeningAmount, string Currency, DateTimeOffset OpenedAt, string? PartyId = null, AccountProductTerms? Terms = null, DateOnly? BusinessDate = null);

public class DepositAccount
{
    public Guid Id { get; set; }
    public decimal OpeningAmount { get; set; }
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "Open";
    public string? PartyId { get; set; }

    public AccountProductTerms? Terms { get; set; }
    public DateOnly? BusinessDate { get; set; }

    public void Apply(AccountOpened opened)
    {
        OpeningAmount = opened.OpeningAmount;
        Currency = opened.Currency;
        Status = "Open";
        PartyId = opened.PartyId;
        Terms = opened.Terms;
        BusinessDate = opened.BusinessDate;
    }
}
