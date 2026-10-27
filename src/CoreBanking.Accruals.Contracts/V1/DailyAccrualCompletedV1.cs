using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accruals.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.DailyAccrualCompletedV1")]
public sealed record DailyAccrualCompletedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid ProductId,
    int ProductVersion,
    DateOnly BusinessDate,
    int AccountsProcessed,
    decimal TotalInterest,
    decimal TotalFees,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public string RunKey { get; init; } = string.Empty;
    public int CalculationVersion { get; init; } = 1;
}
