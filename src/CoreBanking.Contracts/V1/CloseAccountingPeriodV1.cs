namespace CoreBanking.Contracts.V1;

public sealed record CloseAccountingPeriodV1(
    string TenantId,
    Guid CorrelationId,
    Guid PeriodId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd) : IntegrationMessageV1(TenantId, CorrelationId);
