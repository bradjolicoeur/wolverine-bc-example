namespace CoreBanking.Contracts.V1;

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
    string TransactionType) : IntegrationMessageV1(TenantId, CorrelationId);
