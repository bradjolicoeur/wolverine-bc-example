namespace CoreBanking.Accounts.Api.Features;

public sealed record AccountDirectoryQuery(int Page = 1, int PageSize = 20)
{
    public bool IsValid() => Page >= 1 && PageSize is >= 1 and <= 100;
}

public sealed record ProductVersionDisplayLabel(
    string? Name,
    string? ProductType,
    string? FriendlyCode,
    int? MetadataRevision,
    string LabelStatus)
{
    public static ProductVersionDisplayLabel Pending => new(null, null, null, null, "Pending");
}

public sealed record AccountDirectoryItem(
    Guid AccountId,
    Guid? PartyId,
    string? AccountReference,
    string ReferenceStatus,
    string Status,
    string Currency,
    Guid? ProductId,
    int? ProductVersion,
    ProductVersionDisplayLabel Product);

public sealed record AccountDirectoryFreshness(DateTimeOffset CheckedAt)
{
    public string Kind => "transactional";
}

public sealed record AccountDirectoryPage<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalItems,
    bool HasNextPage,
    AccountDirectoryFreshness Freshness);
