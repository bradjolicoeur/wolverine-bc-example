using CoreBanking.Products.Contracts.V1;
using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Persistence;
using Marten;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record RetireProduct(Guid ProductId);

public static class RetireProductHandler
{
    public static async Task<ProductCommandResult> Handle(RetireProduct command, IDocumentSession session, IMessageContext messages)
    {
        var stream = await session.Events.FetchForWriting<DepositProduct>(command.ProductId);
        var product = stream.Aggregate;
        if (product is null) return new(command.ProductId, Error: "Product not found.", Status: 404);
        if (product.Retired) return new(command.ProductId);
        ProductCommandSupport.Audit(session, messages);
        var now = DateTimeOffset.UtcNow;
        stream.AppendOne(new ProductRetired(now));
        foreach (var version in product.Versions)
            session.Store(new ProductVersionDocument(ProductCatalog.VersionId(command.ProductId, version.Version), command.ProductId,
                product.Name, version.Version, version.Terms, version.Published, true));
        await messages.PublishAsync(new ProductRetiredV1(session.TenantId, ProductCommandSupport.Correlation(messages), command.ProductId, now),
            new DeliveryOptions { TenantId = session.TenantId, Headers =
                { ["publisher"] = "CoreBanking.Products.Service", ["source_event_id"] = command.ProductId.ToString("D") } });
        return new(command.ProductId);
    }
}
