using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Finance.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.StatementAvailableV1")]
public sealed record StatementAvailableV1(
    string TenantId,
    Guid CorrelationId,
    Guid StatementId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTimeOffset IssuedAt,
    long EventWatermark,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public int Revision { get; init; } = 1;
    public int? ReplacesRevision { get; init; }
    public long ProjectionWatermark { get; init; }
}
