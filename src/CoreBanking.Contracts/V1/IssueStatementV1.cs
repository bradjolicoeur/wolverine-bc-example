namespace CoreBanking.Contracts.V1;

public sealed record IssueStatementV1(
    string TenantId,
    Guid CorrelationId,
    Guid StatementId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    DateOnly PeriodStart,
    DateOnly PeriodEnd) : IntegrationMessageV1(TenantId, CorrelationId);
