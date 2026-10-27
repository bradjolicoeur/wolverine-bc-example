using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.AccountLifecycleChangedV1")]
public sealed record AccountLifecycleChangedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid SourceEventId,
    string Status,
    DateOnly BusinessDate,
    DateTimeOffset SourceEventTimestamp,
    long? SourceStreamVersion) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
