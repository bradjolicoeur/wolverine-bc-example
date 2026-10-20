using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.AccountFrozenV1")]
public sealed record AccountFrozenV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    DateOnly BusinessDate,
    DateTimeOffset FrozenAt,
    string ReasonCode) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
