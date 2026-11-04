using CoreBanking.Accounts.Api.Messaging;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public static class ProductDisplayMetadataHandler
{
    public static async Task Handle(ProductDisplayMetadataPublishedV1 message, Envelope envelope,
        IDocumentSession session, BankTenantRegistry tenants, CancellationToken cancellationToken)
    {
        ProductCatalogContext.ValidateDisplayMetadata(message);
        ProductCatalogContext.Validate(message.TenantId, message.ProductId, message.ContractVersion,
            message.CorrelationId, envelope, tenants, $"{message.ProductId:D}/{message.ProductVersion}");
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Product display metadata session tenant mismatch.");
        if (message.MetadataRevision == 0) return;

        var id = GetAccountsByPartyEndpoint.ProductVersionDisplayId(message.ProductId, message.ProductVersion);
        var current = await session.LoadAsync<ProductVersionDisplay>(id, cancellationToken);
        if (current is not null)
        {
            if (message.MetadataRevision < current.MetadataRevision) return;
            if (message.MetadataRevision == current.MetadataRevision)
            {
                if (current.Name != message.Name || current.ProductType != message.ProductType || current.FriendlyCode != message.FriendlyCode)
                    throw new InvalidOperationException("Conflicting product display metadata for the same revision.");
                return;
            }
        }
        session.Store(new ProductVersionDisplay
        {
            Id = id,
            ProductId = message.ProductId,
            ProductVersion = message.ProductVersion,
            Name = message.Name,
            ProductType = message.ProductType,
            FriendlyCode = message.FriendlyCode,
            MetadataRevision = message.MetadataRevision
        });
    }
}
