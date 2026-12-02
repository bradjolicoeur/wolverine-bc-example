using CoreBanking.Accounts.Api;
using CoreBanking.Accounts.Api.Features;
using JasperFx.Events;
using Marten.Events;
using Marten.Events.Aggregation;
using Marten.Events.Projections;

namespace CoreBanking.Accounts.Api.Persistence;

public sealed record AccountTransactionReadModel(
    Guid TransactionId,
    Guid SourceEventId,
    string OperationKey,
    string TransactionType,
    decimal Amount,
    string Currency,
    DateOnly? BusinessDate,
    Guid? HoldId,
    long StreamVersion,
    long ProjectionPosition);

public sealed record AccountLifecycleReadModelEvent(
    string State,
    string ReasonCode,
    DateOnly BusinessDate,
    DateTimeOffset OccurredAt,
    DateTimeOffset RecordedAt,
    long StreamVersion,
    long ProjectionPosition);

public sealed class AccountBalanceReadModel
{
    public Guid Id { get; set; }
    public string? PartyId { get; set; }
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "Open";
    public decimal CurrentBalance { get; set; }
    public decimal HeldAmount { get; set; }
    public decimal AvailableBalance => CurrentBalance - HeldAmount;
    public long StreamVersion { get; set; }
    public long ProjectionPosition { get; set; }
    public List<AccountTransactionReadModel> Transactions { get; set; } = [];
    public List<AccountLifecycleReadModelEvent> LifecycleEvents { get; set; } = [];
}

public sealed class AccountBalanceProjection : SingleStreamProjection<AccountBalanceReadModel, Guid>
{
    public void Apply(IEvent<AccountOpened> opened, AccountBalanceReadModel balance)
    {
        balance.Id = opened.StreamId;
        balance.PartyId = opened.Data.PartyId;
        balance.Currency = opened.Data.Currency;
        balance.Status = "Open";
        balance.CurrentBalance = opened.Data.OpeningAmount;
        balance.StreamVersion = opened.Version;
        balance.ProjectionPosition = opened.Sequence;
        balance.Transactions.Add(new AccountTransactionReadModel(
            opened.StreamId,
            opened.StreamId,
            $"account-open:{opened.StreamId:D}",
            "Opening",
            opened.Data.OpeningAmount,
            opened.Data.Currency,
            opened.Data.BusinessDate,
            null,
            opened.Version,
            opened.Sequence));
    }

    public void Apply(IEvent<AccountDisplayReferenceAssigned> assigned, AccountBalanceReadModel balance)
    {
        balance.StreamVersion = assigned.Version;
        balance.ProjectionPosition = assigned.Sequence;
    }

    public void Apply(IEvent<AccountDepositPosted> posted, AccountBalanceReadModel balance)
    {
        balance.CurrentBalance += posted.Data.Amount;
        AddTransaction(balance, posted, posted.Data.TransactionId, posted.Data.SourceEventId,
            posted.Data.OperationKey, "Deposit", posted.Data.Amount, posted.Data.Currency,
            posted.Data.BusinessDate, null);
    }

    public void Apply(IEvent<AccountWithdrawalPosted> posted, AccountBalanceReadModel balance)
    {
        balance.CurrentBalance -= posted.Data.Amount;
        AddTransaction(balance, posted, posted.Data.TransactionId, posted.Data.SourceEventId,
            posted.Data.OperationKey, "Withdrawal", posted.Data.Amount, posted.Data.Currency,
            posted.Data.BusinessDate, null);
    }

    public void Apply(IEvent<AccountFundsHoldPlaced> placed, AccountBalanceReadModel balance)
    {
        balance.HeldAmount += placed.Data.Amount;
        AddTransaction(balance, placed, placed.Data.TransactionId, placed.Data.SourceEventId,
            placed.Data.OperationKey, "HoldPlaced", placed.Data.Amount, placed.Data.Currency,
            placed.Data.BusinessDate, placed.Data.HoldId);
    }

    public void Apply(IEvent<AccountFundsHoldReleased> released, AccountBalanceReadModel balance)
    {
        balance.HeldAmount -= released.Data.Amount;
        AddTransaction(balance, released, released.Data.TransactionId, released.Data.SourceEventId,
            released.Data.OperationKey, "HoldReleased", released.Data.Amount, released.Data.Currency,
            released.Data.BusinessDate, released.Data.HoldId);
    }

    public void Apply(IEvent<AccountAccrualPosted> posted, AccountBalanceReadModel balance)
    {
        if (posted.Data.AccrualType == "FeeAssessed")
            balance.CurrentBalance -= posted.Data.Amount;
        else if (posted.Data.AccrualType == "InterestCapitalized")
            balance.CurrentBalance += posted.Data.Amount;
        AddTransaction(balance, posted, posted.Data.TransactionId, posted.Data.SourceEventId,
            posted.Data.OperationKey, posted.Data.AccrualType, posted.Data.Amount, posted.Data.Currency,
            posted.Data.BusinessDate, null);
    }

    public void Apply(IEvent<AccountFrozen> frozen, AccountBalanceReadModel balance) =>
        AddLifecycleEvent(balance, frozen, "Frozen", frozen.Data.ReasonCode, frozen.Data.BusinessDate, frozen.Data.OccurredAt);

    public void Apply(IEvent<AccountUnfrozen> unfrozen, AccountBalanceReadModel balance) =>
        AddLifecycleEvent(balance, unfrozen, "Open", unfrozen.Data.ReasonCode, unfrozen.Data.BusinessDate, unfrozen.Data.OccurredAt);

    public void Apply(IEvent<AccountMarkedDormant> dormant, AccountBalanceReadModel balance) =>
        AddLifecycleEvent(balance, dormant, "Dormant", dormant.Data.ReasonCode, dormant.Data.BusinessDate, dormant.Data.OccurredAt);

    public void Apply(IEvent<AccountReactivated> reactivated, AccountBalanceReadModel balance) =>
        AddLifecycleEvent(balance, reactivated, "Open", reactivated.Data.ReasonCode, reactivated.Data.BusinessDate, reactivated.Data.OccurredAt);

    public void Apply(IEvent<AccountClosed> closed, AccountBalanceReadModel balance) =>
        AddLifecycleEvent(balance, closed, "Closed", closed.Data.ReasonCode, closed.Data.BusinessDate, closed.Data.OccurredAt);

    private static void AddLifecycleEvent<TEvent>(
        AccountBalanceReadModel balance,
        IEvent<TEvent> @event,
        string state,
        string reasonCode,
        DateOnly businessDate,
        DateTimeOffset occurredAt) where TEvent : notnull
    {
        balance.Status = state;
        balance.StreamVersion = @event.Version;
        balance.ProjectionPosition = @event.Sequence;
        balance.LifecycleEvents.Add(new AccountLifecycleReadModelEvent(
            state, reasonCode, businessDate, occurredAt, @event.Timestamp, @event.Version, @event.Sequence));
    }

    private static void AddTransaction<TEvent>(
        AccountBalanceReadModel balance,
        IEvent<TEvent> @event,
        Guid transactionId,
        Guid sourceEventId,
        string operationKey,
        string transactionType,
        decimal amount,
        string currency,
        DateOnly businessDate,
        Guid? holdId) where TEvent : notnull
    {
        balance.StreamVersion = @event.Version;
        balance.ProjectionPosition = @event.Sequence;
        balance.Transactions.Add(new AccountTransactionReadModel(
            transactionId,
            sourceEventId,
            operationKey,
            transactionType,
            amount,
            currency,
            businessDate,
            holdId,
            @event.Version,
            @event.Sequence));
    }
}
