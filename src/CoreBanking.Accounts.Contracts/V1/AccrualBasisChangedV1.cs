using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.AccrualBasisChangedV1")]
public sealed record AccrualBasisChangedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal BalanceBasis,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
