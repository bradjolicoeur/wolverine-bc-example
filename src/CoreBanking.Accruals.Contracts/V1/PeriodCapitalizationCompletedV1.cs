using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accruals.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.PeriodCapitalizationCompletedV1")]
public sealed record PeriodCapitalizationCompletedV1(
    string TenantId,
    Guid CorrelationId,
    Guid PeriodId,
    DateOnly BusinessDate,
    int AccountsCapitalized,
    decimal TotalCapitalized,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public string RunKey { get; init; } = string.Empty;
    public int CalculationVersion { get; init; } = 1;
}
