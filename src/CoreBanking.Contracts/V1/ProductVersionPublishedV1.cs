namespace CoreBanking.Contracts.V1;

public sealed record ProductVersionPublishedV1(
    string TenantId,
    Guid CorrelationId,
    Guid ProductId,
    int ProductVersion,
    DateOnly EffectiveFrom,
    string Currency,
    decimal AnnualInterestRate,
    string DayCountConvention) : IntegrationMessageV1(TenantId, CorrelationId);
