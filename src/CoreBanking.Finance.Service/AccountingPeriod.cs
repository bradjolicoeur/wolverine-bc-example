using CoreBanking.Accruals.Contracts.V1;

namespace CoreBanking.Finance.Service;

public sealed record AccountingPeriodClosedEvent(
    string TenantId,
    Guid PeriodId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTimeOffset ClosedAt,
    long EventWatermark,
    long TrialBalanceWatermark);

public sealed class AccountingPeriod
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public DateTimeOffset ClosedAt { get; set; }
    public long EventWatermark { get; set; }
    public long TrialBalanceWatermark { get; set; }
    public bool IsClosed { get; set; }

    public void Apply(AccountingPeriodClosedEvent closed)
    {
        Id = closed.PeriodId;
        TenantId = closed.TenantId;
        PeriodStart = closed.PeriodStart;
        PeriodEnd = closed.PeriodEnd;
        ClosedAt = closed.ClosedAt;
        EventWatermark = closed.EventWatermark;
        TrialBalanceWatermark = closed.TrialBalanceWatermark;
        IsClosed = true;
    }
}

public sealed class DailyAccrualCompletionReceipt
{
    public Guid Id { get; set; }
    public Guid AccrualRunId { get; set; }
    public Guid CorrelationId { get; set; }
    public string RunKey { get; set; } = string.Empty;
    public int CalculationVersion { get; set; }
    public Guid ProductId { get; set; }
    public int ProductVersion { get; set; }
    public DateOnly BusinessDate { get; set; }
    public int AccountsProcessed { get; set; }
    public decimal TotalInterest { get; set; }
    public decimal TotalFees { get; set; }
    public string Currency { get; set; } = string.Empty;

    public static DailyAccrualCompletionReceipt From(DailyAccrualCompletedV1 message) => new()
    {
        Id = ReceiptIdentity.For($"{message.AccrualRunId:D}:{message.Currency}"),
        AccrualRunId = message.AccrualRunId,
        CorrelationId = message.CorrelationId,
        RunKey = message.RunKey,
        CalculationVersion = message.CalculationVersion,
        ProductId = message.ProductId,
        ProductVersion = message.ProductVersion,
        BusinessDate = message.BusinessDate,
        AccountsProcessed = message.AccountsProcessed,
        TotalInterest = message.TotalInterest,
        TotalFees = message.TotalFees,
        Currency = message.Currency
    };

    public bool Matches(DailyAccrualCompletionReceipt other) =>
        AccrualRunId == other.AccrualRunId && CorrelationId == other.CorrelationId &&
        RunKey == other.RunKey && CalculationVersion == other.CalculationVersion && ProductId == other.ProductId &&
        ProductVersion == other.ProductVersion && BusinessDate == other.BusinessDate &&
        AccountsProcessed == other.AccountsProcessed && TotalInterest == other.TotalInterest &&
        TotalFees == other.TotalFees && Currency == other.Currency;
}

public sealed class PeriodCapitalizationCompletionReceipt
{
    public Guid Id { get; set; }
    public Guid PeriodId { get; set; }
    public Guid CorrelationId { get; set; }
    public string RunKey { get; set; } = string.Empty;
    public int CalculationVersion { get; set; }
    public DateOnly BusinessDate { get; set; }
    public int AccountsCapitalized { get; set; }
    public decimal TotalCapitalized { get; set; }
    public string Currency { get; set; } = string.Empty;

    public static PeriodCapitalizationCompletionReceipt From(PeriodCapitalizationCompletedV1 message) => new()
    {
        Id = ReceiptIdentity.For($"{message.PeriodId:D}:{message.Currency}"),
        PeriodId = message.PeriodId,
        CorrelationId = message.CorrelationId,
        RunKey = message.RunKey,
        CalculationVersion = message.CalculationVersion,
        BusinessDate = message.BusinessDate,
        AccountsCapitalized = message.AccountsCapitalized,
        TotalCapitalized = message.TotalCapitalized,
        Currency = message.Currency
    };

    public bool Matches(PeriodCapitalizationCompletionReceipt other) =>
        PeriodId == other.PeriodId && CorrelationId == other.CorrelationId &&
        RunKey == other.RunKey && CalculationVersion == other.CalculationVersion && BusinessDate == other.BusinessDate &&
        AccountsCapitalized == other.AccountsCapitalized && TotalCapitalized == other.TotalCapitalized &&
        Currency == other.Currency;
}

public static class ReceiptIdentity
{
    public static Guid For(string value) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))[..16]);
}

public sealed record StatementJournalLine(
    Guid SourceEventId,
    Guid? TransactionId,
    DateOnly BusinessDate,
    string Currency,
    string Account,
    decimal Amount);

public sealed record StatementRevisionIssuedEvent(
    string TenantId,
    Guid StatementId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    string Currency,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    int Revision,
    int? ReplacesRevision,
    string? CorrectionReason,
    DateTimeOffset IssuedAt,
    long EventWatermark,
    long ProjectionWatermark,
    StatementJournalLine[] Lines)
{
    public StatementBalanceSnapshot? Balances { get; init; }
    public string BalanceStatus => Balances is null ? "Unavailable" : "Available";
}

public sealed record StatementBalanceSnapshot(decimal OpeningBalance, decimal ClosingBalance, int CalculationVersion = 1);

public sealed record StatementSnapshot(long EventWatermark, long ProjectionWatermark, string Currency,
    StatementJournalLine[] Lines, StatementBalanceSnapshot? Balances)
{
    public void Validate(string currency)
    {
        if (Currency != currency || EventWatermark < 0 || ProjectionWatermark < EventWatermark ||
            Lines.Any(line => line.Currency != currency || line.Account != "deposit-liability" ||
                decimal.Round(line.Amount, 2) != line.Amount) ||
            Balances is { } balances && (balances.CalculationVersion != 1 ||
                decimal.Round(balances.OpeningBalance, 2) != balances.OpeningBalance ||
                decimal.Round(balances.ClosingBalance, 2) != balances.ClosingBalance ||
                balances.OpeningBalance + Lines.Sum(line => line.Amount) != balances.ClosingBalance))
            throw new InvalidOperationException("Invalid Finance deposit-liability ledger balance snapshot.");
    }
}

public sealed class StatementArtifact
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public Guid AccountId { get; set; }
    public Guid ProductId { get; set; }
    public int ProductVersion { get; set; }
    public string Currency { get; set; } = string.Empty;
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public int CurrentRevision { get; set; }
    public StatementBalanceSnapshot? Balances { get; set; }
    public List<StatementRevisionIssuedEvent> Revisions { get; set; } = [];

    public void Apply(StatementRevisionIssuedEvent issued)
    {
        Id = issued.StatementId;
        TenantId = issued.TenantId;
        AccountId = issued.AccountId;
        ProductId = issued.ProductId;
        ProductVersion = issued.ProductVersion;
        Currency = issued.Currency;
        PeriodStart = issued.PeriodStart;
        PeriodEnd = issued.PeriodEnd;
        CurrentRevision = issued.Revision;
        Balances = issued.Balances;
        Revisions.Add(issued);
    }
}
