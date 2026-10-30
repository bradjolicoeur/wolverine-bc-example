using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;

namespace CoreBanking.Accruals.Service;

public sealed record AccrualAccountTransaction(
    Guid SourceEventId,
    string TransactionType,
    decimal Amount,
    string Currency,
    DateOnly BusinessDate,
    DateTimeOffset? SourceEventTimestamp,
    long? SourceStreamVersion);

public sealed class AccrualAccountSnapshot
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public decimal OpeningBalance { get; set; }
    public DateOnly OpeningBusinessDate { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public long? OpeningStreamVersion { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public long LifecycleStreamVersion { get; set; }
    public AccountProductTermsSnapshotV1? Terms { get; set; }
    public List<AccrualAccountTransaction> Transactions { get; set; } = [];

    public decimal BalanceAsOf(DateOnly date) => date < OpeningBusinessDate ? 0m : OpeningBalance + Transactions
        .Where(transaction => transaction.BusinessDate <= date)
        .Sum(transaction => transaction.TransactionType switch
        {
            "Deposit" or "InterestCapitalized" => transaction.Amount,
            "Withdrawal" or "FeeAssessed" => -transaction.Amount,
            _ => 0m
        });

    public AccrualAccountTransaction? LatestInputAsOf(DateOnly date) => Transactions
        .Where(transaction => transaction.BusinessDate <= date)
        .OrderByDescending(transaction => transaction.BusinessDate)
        .ThenByDescending(transaction => transaction.SourceStreamVersion ?? 0)
        .ThenByDescending(transaction => transaction.SourceEventTimestamp)
        .FirstOrDefault();

    public bool HasSourceEvent(Guid sourceEventId) =>
        Transactions.Any(transaction => transaction.SourceEventId == sourceEventId);
}

public sealed record AccrualBatchStarted(
    string TenantId,
    Guid BatchId,
    Guid CorrelationId,
    Guid ProductId,
    int ProductVersion,
    DateOnly BusinessDate,
    string RunType,
    string RunKey,
    string TimeZoneId,
    int CalculationVersion,
    DateTimeOffset StartedAt)
{
    public string Currency { get; init; } = "USD";
}

public sealed record AccrualDateRunLock(string Id, Guid BatchId, DateOnly BusinessDate, string RunType);

public sealed record AccrualCalculated(
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    string OperationKey,
    string AccrualType,
    string? FeeCode,
    DateOnly BusinessDate,
    decimal BasisBalance,
    string Currency,
    decimal Amount,
    string DayCountConvention,
    string RoundingPolicy,
    int CalculationVersion,
    DateTimeOffset? SourceEventTimestamp,
    long? SourceStreamVersion);

public sealed record AccrualBatchCompleted(Guid BatchId, DateTimeOffset CompletedAt, int ResultCount)
{
    public int AccountsProcessed { get; init; }
}
public sealed record AccrualPostingAcknowledged(Guid AccountId, Guid SourceEventId, DateTimeOffset AcknowledgedAt);
public sealed record AccrualBatchPosted(DateTimeOffset PostedAt);
public sealed record DailyAccrualCompletionPublished(Guid CompletionId, DateTimeOffset PublishedAt);

public sealed record CapitalizationBatchStarted(
    string TenantId, Guid BatchId, Guid CorrelationId, DateOnly BusinessDate,
    string RunKey, string TimeZoneId, int CalculationVersion, DateTimeOffset StartedAt);

public sealed record CapitalizationRequested(
    string TenantId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    string OperationKey,
    string RunKey,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency,
    int CalculationVersion,
    decimal BasisBalance,
    string DayCountConvention,
    string RoundingPolicy,
    DateTimeOffset? SourceEventTimestamp,
    long? SourceStreamVersion,
    DateTimeOffset RequestedAt);

public sealed record CapitalizationRequestsCheckpointed(
    Guid BatchId, DateTimeOffset CheckpointedAt, int AccountCount)
{
    public string[] Currencies { get; init; } = [];
}
public sealed record CapitalizationApplied(Guid AccountId, Guid SourceEventId, DateTimeOffset AppliedAt);
public sealed record CapitalizationBatchApplied(DateTimeOffset CompletedAt);
public sealed record PeriodCapitalizationCompletionPublished(Guid CompletionId, DateTimeOffset PublishedAt);

public sealed class AccrualBatch
{
    public Guid Id { get; set; }
    public bool Completed { get; set; }
    public Guid ProductId { get; set; }
    public int ProductVersion { get; set; }
    public DateOnly BusinessDate { get; set; }
    public string RunKey { get; set; } = string.Empty;
    public int CalculationVersion { get; set; }
    public string Currency { get; set; } = "USD";
    public int AccountsProcessed { get; set; }
    public Guid CompletionId { get; set; }
    public bool CompletionPublished { get; set; }
    public List<AccrualCalculated> Results { get; set; } = [];
    public List<Guid> AcknowledgedSourceEventIds { get; set; } = [];
    public bool Posted { get; set; }

    public void Apply(AccrualBatchStarted started)
    {
        Id = started.BatchId;
        ProductId = started.ProductId;
        ProductVersion = started.ProductVersion;
        BusinessDate = started.BusinessDate;
        RunKey = started.RunKey;
        CalculationVersion = started.CalculationVersion;
        Currency = started.Currency;
        Currency = started.Currency;
    }

    public void Apply(AccrualCalculated calculated) => Results.Add(calculated);

    public void Apply(AccrualBatchCompleted completed)
    {
        Completed = true;
        AccountsProcessed = completed.AccountsProcessed;
    }

    public void Apply(AccrualPostingAcknowledged acknowledged)
    {
        if (!AcknowledgedSourceEventIds.Contains(acknowledged.SourceEventId))
            AcknowledgedSourceEventIds.Add(acknowledged.SourceEventId);
    }

    public void Apply(AccrualBatchPosted _) => Posted = true;

    public void Apply(DailyAccrualCompletionPublished published)
    {
        CompletionPublished = true;
        CompletionId = published.CompletionId;
    }
}

public sealed class CapitalizationBatch
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public Guid CorrelationId { get; set; }
    public DateOnly BusinessDate { get; set; }
    public string RunKey { get; set; } = string.Empty;
    public int CalculationVersion { get; set; }
    public bool RequestsCheckpointed { get; set; }
    public bool Applied { get; set; }
    public bool CompletionPublished { get; set; }
    public Guid CompletionId { get; set; }
    public string[] Currencies { get; set; } = [];
    public List<CapitalizationRequested> Requests { get; set; } = [];
    public List<Guid> AppliedSourceEventIds { get; set; } = [];

    public void Apply(CapitalizationBatchStarted started)
    {
        Id = started.BatchId;
        TenantId = started.TenantId;
        CorrelationId = started.CorrelationId;
        BusinessDate = started.BusinessDate;
        RunKey = started.RunKey;
        CalculationVersion = started.CalculationVersion;
    }

    public void Apply(CapitalizationRequested request) => Requests.Add(request);

    public void Apply(CapitalizationRequestsCheckpointed checkpointed)
    {
        RequestsCheckpointed = true;
        Currencies = checkpointed.Currencies;
    }

    public void Apply(CapitalizationApplied applied)
    {
        if (!AppliedSourceEventIds.Contains(applied.SourceEventId))
            AppliedSourceEventIds.Add(applied.SourceEventId);
    }

    public void Apply(CapitalizationBatchApplied _) => Applied = true;

    public void Apply(PeriodCapitalizationCompletionPublished published)
    {
        CompletionPublished = true;
        CompletionId = published.CompletionId;
    }
}

public static class AccrualDemoPolicy
{
    public static readonly string[] SupportedCurrencies = ["USD", "CAD", "EUR"];
    public const string TimeZoneId = "America/New_York";
    public const string DailyCutoff = "17:00 local time";
    public const string Calendar = "Every calendar day; no holiday or business-day adjustment.";
    public const string FeeTreatment = "Each published product fee rule is assessed once per daily run.";
    public const string LateInputTreatment = "Valid late facts retain their original business date and are not auto-routed; completed accrual batches and close watermarks remain immutable, and a reason-coded reissue after Finance catches up is required for an issued statement to include an in-period fact.";
    public const string CapitalizationTreatment = "Month-end capitalization uses the account's recorded uncapitalized interest.";
    public const string EmptyDailyBatchTreatment = "When a tenant has no eligible accounts, emit one zero-result no-product completion per supported currency.";
    public const string DailyCompletionSemantics = "Daily completion is per product/version batch; a no-product batch represents a tenant date with no eligible accounts.";
}
