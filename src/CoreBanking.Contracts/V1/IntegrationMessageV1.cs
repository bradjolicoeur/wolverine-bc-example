namespace CoreBanking.Contracts.V1;

public abstract record IntegrationMessageV1(string TenantId, Guid CorrelationId)
{
    public int ContractVersion { get; init; } = 1;
}
