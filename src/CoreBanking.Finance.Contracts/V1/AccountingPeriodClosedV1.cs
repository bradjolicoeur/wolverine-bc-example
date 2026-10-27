using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Finance.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.AccountingPeriodClosedV1")]
public sealed record AccountingPeriodClosedV1(
    string TenantId,
    Guid CorrelationId,
    Guid PeriodId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTimeOffset ClosedAt) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public long EventWatermark { get; init; }
    public long TrialBalanceWatermark { get; init; }
}
