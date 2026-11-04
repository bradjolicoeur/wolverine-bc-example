namespace CoreBanking.Finance.Service.Features;

public sealed record StatementCollectionQuery(int Page = 1, int PageSize = 20)
{
    public bool IsValid() => Page >= 1 && PageSize is >= 1 and <= 100;
}

public sealed record StatementCollectionItem(
    Guid AccountId,
    Guid StatementId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    int Revision,
    long StatementProjectionPosition,
    DateTimeOffset? LastStatementProjectedAt)
{
    public string BalanceStatus { get; init; } = "Unavailable";
}

public sealed record StatementCollectionFreshness(
    long ProjectionPosition,
    long TargetPosition,
    bool IsFresh,
    DateTimeOffset CheckedAt)
{
    public string Kind => "async";
    public DateTimeOffset? LastProjectionProgressUpdatedAt { get; init; }
    public double? ProjectionProgressUpdateAgeSeconds { get; init; }
}

public sealed record StatementCollectionPage<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalItems,
    bool HasNextPage,
    StatementCollectionFreshness Freshness);
