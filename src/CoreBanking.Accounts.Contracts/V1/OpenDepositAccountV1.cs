using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.OpenDepositAccountV1")]
public sealed record OpenDepositAccountV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid PartyId,
    Guid ProductId,
    int ProductVersion,
    string Currency,
    DateOnly BusinessDate,
    DateTimeOffset OpenedAt,
    decimal OpeningAmount) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
