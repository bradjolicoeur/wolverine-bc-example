using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Products.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.ProductRetiredV1")]
public sealed record ProductRetiredV1(string TenantId, Guid CorrelationId, Guid ProductId, DateTimeOffset RetiredAt) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
