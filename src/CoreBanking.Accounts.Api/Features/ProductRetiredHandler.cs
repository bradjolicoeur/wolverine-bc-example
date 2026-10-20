using CoreBanking.Accounts.Api.Messaging;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public static class ProductRetiredHandler
{
    public static async Task Handle(ProductRetiredV1 message, Envelope envelope, IDocumentSession session, BankTenantRegistry tenants)
    {
        ProductCatalogContext.Validate(message.TenantId, message.ProductId, message.ContractVersion, message.CorrelationId,
            envelope, tenants, message.ProductId.ToString("D"));
        if (session.TenantId != message.TenantId || message.RetiredAt == default)
            throw new InvalidOperationException("Invalid retirement context.");
        var product = await session.LoadAsync<AvailableProduct>(message.ProductId) ?? new AvailableProduct { Id = message.ProductId };
        product.Retired = true;
        session.Store(product);
    }
}
