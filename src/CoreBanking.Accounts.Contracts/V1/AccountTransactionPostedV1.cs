using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Accounts.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.AccountTransactionPostedV1")]
public sealed record AccountTransactionPostedV1(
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
    string Currency,
    string TransactionType) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
    public DateTimeOffset? SourceEventTimestamp { get; init; }
    public long? SourceStreamVersion { get; init; }
}
