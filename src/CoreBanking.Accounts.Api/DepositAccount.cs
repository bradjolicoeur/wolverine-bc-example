namespace CoreBanking.Accounts.Api;

public record AccountOpened(decimal OpeningAmount, string Currency, DateTimeOffset OpenedAt, string? PartyId = null, AccountProductTerms? Terms = null, DateOnly? BusinessDate = null);

public sealed record AccountDepositPosted(
    Guid TransactionId,
    Guid SourceEventId,
    string OperationKey,
    decimal Amount,
    string Currency,
    DateOnly BusinessDate,
    DateTimeOffset PostedAt);

public sealed record AccountWithdrawalPosted(
    Guid TransactionId,
    Guid SourceEventId,
    string OperationKey,
    decimal Amount,
    string Currency,
    DateOnly BusinessDate,
    DateTimeOffset PostedAt);

public sealed record AccountFundsHoldPlaced(
    Guid TransactionId,
    Guid SourceEventId,
    string OperationKey,
    Guid HoldId,
    decimal Amount,
    string Currency,
    DateOnly BusinessDate,
    DateTimeOffset PlacedAt);

public sealed record AccountFundsHoldReleased(
    Guid TransactionId,
    Guid SourceEventId,
    string OperationKey,
    Guid HoldId,
    decimal Amount,
    string Currency,
    DateOnly BusinessDate,
    DateTimeOffset ReleasedAt);

public sealed record AccountFrozen(
    string OperationKey,
    string ReasonCode,
    DateOnly BusinessDate,
    DateTimeOffset OccurredAt);

public sealed record AccountUnfrozen(
    string OperationKey,
    string ReasonCode,
    DateOnly BusinessDate,
    DateTimeOffset OccurredAt);

public sealed record AccountMarkedDormant(
    string OperationKey,
    string ReasonCode,
    DateOnly BusinessDate,
    DateTimeOffset OccurredAt);

public sealed record AccountReactivated(
    string OperationKey,
    string ReasonCode,
    DateOnly BusinessDate,
    DateTimeOffset OccurredAt);

public sealed record AccountClosed(
    string OperationKey,
    string ReasonCode,
    DateOnly BusinessDate,
    DateTimeOffset OccurredAt);

public class DepositAccount
{
    public Guid Id { get; set; }
    public decimal OpeningAmount { get; set; }
    public decimal CurrentBalance { get; set; }
    public Dictionary<Guid, decimal> Holds { get; set; } = [];
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "Open";
    public string? PartyId { get; set; }

    public AccountProductTerms? Terms { get; set; }
    public DateOnly? BusinessDate { get; set; }
    public decimal HeldAmount => Holds.Values.Sum();
    public decimal AvailableBalance => CurrentBalance - HeldAmount;

    public void Apply(AccountOpened opened)
    {
        OpeningAmount = opened.OpeningAmount;
        CurrentBalance = opened.OpeningAmount;
        Currency = opened.Currency;
        Status = "Open";
        PartyId = opened.PartyId;
        Terms = opened.Terms;
        BusinessDate = opened.BusinessDate;
    }

    public void Apply(AccountDepositPosted posted) => CurrentBalance += posted.Amount;

    public void Apply(AccountWithdrawalPosted posted) => CurrentBalance -= posted.Amount;

    public void Apply(AccountFundsHoldPlaced placed) => Holds.Add(placed.HoldId, placed.Amount);

    public void Apply(AccountFundsHoldReleased released) => Holds.Remove(released.HoldId);

    public void Apply(AccountFrozen _) => Status = "Frozen";

    public void Apply(AccountUnfrozen _) => Status = "Open";

    public void Apply(AccountMarkedDormant _) => Status = "Dormant";

    public void Apply(AccountReactivated _) => Status = "Open";

    public void Apply(AccountClosed _) => Status = "Closed";
}
