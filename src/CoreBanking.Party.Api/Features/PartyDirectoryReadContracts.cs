namespace CoreBanking.Party.Api.Features;

public enum PartyDirectoryEligibility
{
    Eligible,
    Pending,
    Ineligible,
    All
}

public sealed record PartyDirectoryQuery(
    string Query,
    PartyDirectoryEligibility Eligibility = PartyDirectoryEligibility.Eligible,
    int Page = 1,
    int PageSize = 20)
{
    public bool IsValid() => Query is not null && Query.Length is >= 2 and <= 120 &&
        Query == Query.Trim() && Enum.IsDefined(Eligibility) && Page >= 1 && PageSize is >= 1 and <= 100 && (long)(Page - 1) * PageSize <= int.MaxValue;
}

public sealed record PartyDirectoryLocality(string City, string Country);

public sealed record PartyDirectoryItem(
    Guid PartyId,
    string DisplayName,
    string? SyntheticDocumentReference,
    PartyDirectoryLocality? Locality,
    string? MaskedReference,
    string Eligibility,
    int DirectoryRevision,
    DateTimeOffset? EligibilityDecisionAt);

public sealed record PartyDirectoryFreshness(DateTimeOffset CheckedAt)
{
    public string Kind => "transactional";
}

public sealed record PartyDirectoryPage<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalItems,
    bool HasNextPage,
    PartyDirectoryFreshness Freshness);

public sealed record PartySummaryResponse(
    Guid PartyId,
    string DisplayName,
    string? SyntheticDocumentReference,
    PartyDirectoryLocality? Locality,
    string? MaskedReference,
    string Eligibility,
    int DirectoryRevision,
    DateTimeOffset? EligibilityDecisionAt,
    PartyDirectoryFreshness Freshness);
