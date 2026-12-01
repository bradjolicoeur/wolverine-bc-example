namespace CoreBanking.Finance.Service;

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
