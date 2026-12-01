namespace CoreBanking.Products.Service.Features;

public enum ProductCatalogStatus
{
    All,
    Draft,
    Published,
    Retired
}

public sealed record ProductCatalogQuery(
    ProductCatalogStatus Status = ProductCatalogStatus.All,
    string? Query = null,
    int Page = 1,
    int PageSize = 20)
{
    public bool IsValid() => Enum.IsDefined(Status) && Page >= 1 && PageSize is >= 1 and <= 100 &&
        (Query is null || (Query.Length is >= 2 and <= 120 && Query == Query.Trim()));
}

public sealed record ProductCatalogVersion(
    int ProductVersion,
    bool Published,
    DateOnly EffectiveFrom,
    string Currency,
    decimal AnnualInterestRate);

public sealed record ProductCatalogItem(
    Guid ProductId,
    string Name,
    string? ProductType,
    string? FriendlyCode,
    bool Retired,
    string Status,
    IReadOnlyList<ProductCatalogVersion> Versions,
    int? LatestPublishedVersion,
    bool HasDraftVersions);

public sealed record ProductCatalogFreshness(
    long ProjectionPosition,
    long TargetPosition,
    bool IsFresh,
    DateTimeOffset CheckedAt)
{
    public string Kind => "async";
    public DateTimeOffset? LastProjectionProgressUpdatedAt { get; init; }
    public double? ProjectionProgressUpdateAgeSeconds { get; init; }
}

public sealed record ProductCatalogPage<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalItems,
    bool HasNextPage,
    ProductCatalogFreshness Freshness);
