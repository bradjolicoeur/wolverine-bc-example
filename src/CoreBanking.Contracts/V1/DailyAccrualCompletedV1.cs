namespace CoreBanking.Contracts.V1;

public sealed record DailyAccrualCompletedV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccrualRunId,
    Guid ProductId,
    int ProductVersion,
    DateOnly BusinessDate,
    int AccountsProcessed,
    decimal TotalInterest,
    decimal TotalFees,
    string Currency) : IntegrationMessageV1(TenantId, CorrelationId);
