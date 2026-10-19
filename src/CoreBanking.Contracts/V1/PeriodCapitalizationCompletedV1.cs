namespace CoreBanking.Contracts.V1;

public sealed record PeriodCapitalizationCompletedV1(
    string TenantId,
    Guid CorrelationId,
    Guid PeriodId,
    DateOnly BusinessDate,
    int AccountsCapitalized,
    decimal TotalCapitalized,
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
