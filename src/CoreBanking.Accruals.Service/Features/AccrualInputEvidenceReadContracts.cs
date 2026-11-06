using CoreBanking.Accounts.Contracts.V1;

namespace CoreBanking.Accruals.Service.Features;

public sealed record AccrualInputEvidenceQuery(DateOnly BusinessDate, IReadOnlyList<Guid> SourceEventIds)
{
    public const int MaximumSourceEventIds = 100;

    public bool IsValid() => BusinessDate != default && SourceEventIds is not null &&
        SourceEventIds.Count <= MaximumSourceEventIds &&
        SourceEventIds.All(id => id != Guid.Empty) &&
        SourceEventIds.Distinct().Count() == SourceEventIds.Count;
}

public sealed record AccrualInputEvidenceResponse(
    Guid AccountId,
    bool OpeningObserved,
    DateOnly? OpeningBusinessDate,
    Guid? ProductId,
    int? ProductVersion,
    string? Currency,
    IReadOnlyList<Guid> ObservedSourceEventIds,
    IReadOnlyList<Guid> MissingSourceEventIds,
    DateTimeOffset CheckedAt,
    decimal? OpeningBalance = null,
    AccountProductTermsSnapshotV1? Terms = null);
