using CoreBanking.Products.Contracts.V1;
using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Persistence;
using Marten;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record PublishProductVersion(Guid ProductId, int ProductVersion);

public static class PublishProductVersionHandler
{
    public static async Task<ProductCommandResult> Handle(PublishProductVersion command, IDocumentSession session, IMessageContext messages)
    {
        var stream = await session.Events.FetchForWriting<DepositProduct>(command.ProductId);
        var product = stream.Aggregate;
        var version = product?.Versions.SingleOrDefault(v => v.Version == command.ProductVersion);
        if (product is null || version is null) return new(command.ProductId, Error: "Product version not found.", Status: 404);
        if (product.Retired) return new(command.ProductId, Error: "Product is retired.", Status: 409);
        if (version.Published) return new(command.ProductId, command.ProductVersion);
        if (product.Versions.Any(v => v.Published && v.Version > command.ProductVersion))
            return new(command.ProductId, Error: "Cannot publish an older version after a later one.", Status: 409);
        ProductCommandSupport.Audit(session, messages);
        stream.AppendOne(new ProductVersionPublished(command.ProductVersion, DateTimeOffset.UtcNow));
        session.Store(new ProductVersionDocument(ProductCatalog.VersionId(command.ProductId, version.Version), command.ProductId,
            product.Name, version.Version, version.Terms, true, false));
        var terms = version.Terms;
        await messages.PublishAsync(new ProductVersionPublishedV1(session.TenantId, ProductCommandSupport.Correlation(messages),
            command.ProductId, version.Version, terms.EffectiveFrom, terms.Currency, terms.AnnualInterestRate, terms.DayCountConvention)
            { FeeRules = terms.FeeRules, RoundingPolicy = terms.RoundingPolicy }, new DeliveryOptions
            {
                TenantId = session.TenantId,
                Headers = { ["publisher"] = "CoreBanking.Products.Service", ["source_event_id"] = $"{command.ProductId:D}/{version.Version}" }
            });
        return new(command.ProductId, version.Version);
    }
}
