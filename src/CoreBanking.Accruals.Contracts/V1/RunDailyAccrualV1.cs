using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accruals.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.RunDailyAccrualV1")]
public sealed record RunDailyAccrualV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid ProductId,
    int ProductVersion,
    DateOnly BusinessDate,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
