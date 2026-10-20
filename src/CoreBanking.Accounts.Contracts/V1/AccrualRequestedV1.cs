using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.AccrualRequestedV1")]
public sealed record AccrualRequestedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid AccrualRunId,
    DateOnly BusinessDate,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
