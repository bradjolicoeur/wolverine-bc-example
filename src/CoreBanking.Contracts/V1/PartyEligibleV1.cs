namespace CoreBanking.Contracts.V1;

public sealed record PartyEligibleV1(
    string TenantId,
    Guid CorrelationId,
    Guid PartyId,
    DateTimeOffset EligibleAt) : IntegrationMessageV1(TenantId, CorrelationId);
