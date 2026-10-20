using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Finance.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.CloseAccountingPeriodV1")]
public sealed record CloseAccountingPeriodV1(
    string TenantId,
    Guid CorrelationId,
    Guid PeriodId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
