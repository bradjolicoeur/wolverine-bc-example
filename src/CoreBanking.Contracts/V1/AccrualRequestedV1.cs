namespace CoreBanking.Contracts.V1;

public sealed record AccrualRequestedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid AccrualRunId,
    DateOnly BusinessDate,
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
