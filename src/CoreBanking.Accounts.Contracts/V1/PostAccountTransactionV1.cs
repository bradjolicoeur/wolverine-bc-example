using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.PostAccountTransactionV1")]
public sealed record PostAccountTransactionV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid TransactionId,
    Guid SourceEventId,
    string OperationKey,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
