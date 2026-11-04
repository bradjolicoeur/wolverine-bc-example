using CoreBanking.Contracts.Abstractions;
using Wolverine.Attributes;

namespace CoreBanking.Products.Contracts.V1;

[MessageIdentity("CoreBanking.Contracts.V1.ProductDisplayMetadataPublishedV1")]
public sealed record ProductDisplayMetadataPublishedV1(
    string TenantId,
    Guid CorrelationId,
    Guid ProductId,
    int ProductVersion,
    string Name,
    string? ProductType,
    string? FriendlyCode,
    int MetadataRevision) : IIntegrationMessageV1
{
    public int ContractVersion { get; init; } = 1;
}
