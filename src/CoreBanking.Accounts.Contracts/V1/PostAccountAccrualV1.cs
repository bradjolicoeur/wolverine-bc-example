using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.PostAccountAccrualV1")]
public sealed record PostAccountAccrualV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    string OperationKey,
    Guid SourceEventId,
    string RunKey,
    DateOnly BusinessDate,
    string AccrualType,
    decimal Amount,
    string Currency,
    decimal BasisBalance,
    string DayCountConvention,
    string RoundingPolicy,
    string? FeeCode,
    int CalculationVersion,
    DateTimeOffset? SourceEventTimestamp,
    long? SourceStreamVersion) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
