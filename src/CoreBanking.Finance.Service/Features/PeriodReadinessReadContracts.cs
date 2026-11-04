namespace CoreBanking.Finance.Service.Features;

public sealed record PeriodReadinessQuery(DateOnly PeriodStart, DateOnly PeriodEnd)
{
    public bool IsValid() => PeriodStart != default && PeriodEnd >= PeriodStart;
}

public sealed record MissingDailyAccrualCompletion(
    DateOnly BusinessDate,
    Guid ProductId,
    int ProductVersion,
    string Currency);

public sealed record PeriodReadinessResponse(
    Guid PeriodId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    IReadOnlyList<MissingDailyAccrualCompletion> MissingDailyCompletions,
    IReadOnlyList<string> MissingCapitalizationCurrencies,
    bool? TrialBalanceFresh,
    bool? TrialBalanceBalanced,
    bool Closed,
    DateTimeOffset CheckedAt);
