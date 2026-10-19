namespace CoreBanking.Contracts.V1;

public sealed record OpenDepositAccountV1(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid PartyId,
    Guid ProductId,
    int ProductVersion,
    string Currency,
    DateOnly BusinessDate,
    DateTimeOffset OpenedAt,
    decimal OpeningAmount) : IntegrationMessageV1(TenantId, CorrelationId);
