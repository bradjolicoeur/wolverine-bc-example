namespace CoreBanking.Contracts.V1;

public sealed record AccountingPeriodClosedV1(
    string TenantId,
    Guid CorrelationId,
    Guid PeriodId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTimeOffset ClosedAt) : IntegrationMessageV1(TenantId, CorrelationId);
