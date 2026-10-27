using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.AccountAccrualPostedV1")]
public sealed record AccountAccrualPostedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    string OperationKey,
    string RunKey,
    DateOnly BusinessDate,
    string AccrualType,
    string? FeeCode,
    decimal Amount,
    decimal BasisBalance,
    string Currency,
    string DayCountConvention,
    string RoundingPolicy,
    int CalculationVersion,
    DateTimeOffset? SourceEventTimestamp,
    long? SourceStreamVersion,
    DateTimeOffset AccountEventTimestamp,
    long? AccountEventStreamVersion) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
