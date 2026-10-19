namespace CoreBanking.Contracts.V1;

public sealed record FeeAssessedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency,
    string FeeCode) : IntegrationMessageV1(TenantId, CorrelationId);
