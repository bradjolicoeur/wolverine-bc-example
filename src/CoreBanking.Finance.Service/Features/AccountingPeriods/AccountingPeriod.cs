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
