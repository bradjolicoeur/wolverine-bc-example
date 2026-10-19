namespace CoreBanking.Contracts.V1;

public sealed record AccrualBasisChangedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal BalanceBasis,
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
