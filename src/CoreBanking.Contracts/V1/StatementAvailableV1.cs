namespace CoreBanking.Contracts.V1;

public sealed record StatementAvailableV1(
    string TenantId,
    Guid CorrelationId,
    Guid StatementId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTimeOffset IssuedAt,
    long EventWatermark,
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
