using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Persistence;
using Marten;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record DefineProductTerms(Guid ProductId, ProductTerms Terms);

public static class DefineProductTermsHandler
{
    public static async Task<ProductCommandResult> Handle(DefineProductTerms command, IDocumentSession session, IMessageContext messages)
    {
        if (command.Terms is null || !command.Terms.IsValid())
            return new(command.ProductId, Error: "Invalid product terms.", Status: 400);
        var stream = await session.Events.FetchForWriting<DepositProduct>(command.ProductId);
        var product = stream.Aggregate;
        if (product is null) return new(command.ProductId, Error: "Product not found.", Status: 404);
        if (product.Retired || product.Versions.Any(v => v.Terms.EffectiveFrom >= command.Terms.EffectiveFrom))
            return new(command.ProductId, Error: "Product is retired or effective date does not strictly increase.", Status: 409);
        ProductCommandSupport.Audit(session, messages);
        var version = product.Versions.Count + 1;
        stream.AppendOne(new ProductTermsDefined(version, command.Terms));
        session.Store(new ProductVersionDocument(ProductCatalog.VersionId(command.ProductId, version), command.ProductId,
            product.Name, version, command.Terms, false, false));
        return new(command.ProductId, version, Status: 201);
    }
}
