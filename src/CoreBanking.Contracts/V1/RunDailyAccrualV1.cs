namespace CoreBanking.Contracts.V1;

public sealed record RunDailyAccrualV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid ProductId,
    int ProductVersion,
    DateOnly BusinessDate,
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
