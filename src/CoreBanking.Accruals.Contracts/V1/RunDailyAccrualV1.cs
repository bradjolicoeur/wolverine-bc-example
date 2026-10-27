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
    public string RunType { get; init; } = "Daily";
    public string RunKey { get; init; } = string.Empty;
    public string TimeZoneId { get; init; } = "America/New_York";
    public int CalculationVersion { get; init; } = 1;
}
