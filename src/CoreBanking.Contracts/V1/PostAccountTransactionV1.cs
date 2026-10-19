namespace CoreBanking.Contracts.V1;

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
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
