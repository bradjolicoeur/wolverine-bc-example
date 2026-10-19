namespace CoreBanking.Contracts.V1;

public sealed record AccountFrozenV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    DateOnly BusinessDate,
    DateTimeOffset FrozenAt,
    string ReasonCode) : IntegrationMessageV1(TenantId, CorrelationId);
