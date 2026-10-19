namespace CoreBanking.Contracts.V1;

public sealed record CapitalizeInterestV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
