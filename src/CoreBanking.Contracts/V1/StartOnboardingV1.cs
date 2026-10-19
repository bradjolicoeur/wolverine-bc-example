namespace CoreBanking.Contracts.V1;

public sealed record StartOnboardingV1(
    string TenantId,
    Guid CorrelationId,
    Guid PartyId,
    string PartyKind,
    string DisplayName) : IntegrationMessageV1(TenantId, CorrelationId);
