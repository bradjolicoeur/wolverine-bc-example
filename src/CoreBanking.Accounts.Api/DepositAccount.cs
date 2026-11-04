using CoreBanking.Accounts.Api.Features;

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

public sealed record AccountAccrualPosted(
    Guid TransactionId,
    Guid SourceEventId,
    Guid ProductId,
    int ProductVersion,
    string OperationKey,
    string RunKey,
    string AccrualType,
    string? FeeCode,
    decimal Amount,
    string Currency,
    DateOnly BusinessDate,
    decimal BasisBalance,
    string DayCountConvention,
    string RoundingPolicy,
    int CalculationVersion,
    DateTimeOffset? SourceEventTimestamp,
    long? SourceStreamVersion,
    DateTimeOffset PostedAt);

public class DepositAccount
{
    public Guid Id { get; set; }
    public decimal OpeningAmount { get; set; }
    public decimal CurrentBalance { get; set; }
    public decimal AccruedInterest { get; set; }
    public Dictionary<Guid, decimal> Holds { get; set; } = [];
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "Open";
    public string? PartyId { get; set; }
    public string? AccountReference { get; set; }

    public AccountProductTerms? Terms { get; set; }
    public DateOnly? BusinessDate { get; set; }
    public DateOnly? LatestBusinessDate { get; set; }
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
        LatestBusinessDate = opened.BusinessDate;
    }

    public void Apply(AccountDisplayReferenceAssigned assigned) => AccountReference = assigned.Reference;

    public void Apply(AccountDepositPosted posted)
    {
        CurrentBalance += posted.Amount;
        AdvanceBusinessDate(posted.BusinessDate);
    }

    public void Apply(AccountWithdrawalPosted posted)
    {
        CurrentBalance -= posted.Amount;
        AdvanceBusinessDate(posted.BusinessDate);
    }

    public void Apply(AccountFundsHoldPlaced placed)
    {
        Holds.Add(placed.HoldId, placed.Amount);
        AdvanceBusinessDate(placed.BusinessDate);
    }

    public void Apply(AccountFundsHoldReleased released)
    {
        Holds.Remove(released.HoldId);
        AdvanceBusinessDate(released.BusinessDate);
    }

    public void Apply(AccountAccrualPosted posted)
    {
        switch (posted.AccrualType)
        {
            case "InterestAccrued":
                AccruedInterest += posted.Amount;
                break;
            case "FeeAssessed":
                CurrentBalance -= posted.Amount;
                break;
            case "InterestCapitalized":
                if (posted.Amount > AccruedInterest)
                    throw new InvalidOperationException("Capitalization exceeds the account's recorded uncapitalized interest.");
                AccruedInterest -= posted.Amount;
                CurrentBalance += posted.Amount;
                break;
            default:
                throw new InvalidOperationException($"Unsupported account accrual type: {posted.AccrualType}.");
        }
        AdvanceBusinessDate(posted.BusinessDate);
    }

    public void Apply(AccountFrozen frozen)
    {
        Status = "Frozen";
        AdvanceBusinessDate(frozen.BusinessDate);
    }

    public void Apply(AccountUnfrozen unfrozen)
    {
        Status = "Open";
        AdvanceBusinessDate(unfrozen.BusinessDate);
    }

    public void Apply(AccountMarkedDormant dormant)
    {
        Status = "Dormant";
        AdvanceBusinessDate(dormant.BusinessDate);
    }

    public void Apply(AccountReactivated reactivated)
    {
        Status = "Open";
        AdvanceBusinessDate(reactivated.BusinessDate);
    }

    public void Apply(AccountClosed closed)
    {
        Status = "Closed";
        AdvanceBusinessDate(closed.BusinessDate);
    }

    private void AdvanceBusinessDate(DateOnly date)
    {
        if (LatestBusinessDate is null || date > LatestBusinessDate)
            LatestBusinessDate = date;
    }
}
