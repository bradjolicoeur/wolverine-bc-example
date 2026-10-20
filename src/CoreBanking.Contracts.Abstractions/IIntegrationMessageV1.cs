namespace CoreBanking.Contracts.Abstractions;

public interface IIntegrationMessageV1
{
    string TenantId { get; }
    Guid CorrelationId { get; }
    int ContractVersion { get; }
}
