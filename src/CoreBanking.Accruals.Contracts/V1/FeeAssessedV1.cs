using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accruals.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.FeeAssessedV1")]
public sealed record FeeAssessedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency,
    string FeeCode) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
