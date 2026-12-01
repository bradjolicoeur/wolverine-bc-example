using CoreBanking.Products.Contracts.V1;
using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Persistence;
using Marten;
using Microsoft.Extensions.Options;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record PublishProductVersion(Guid ProductId, int ProductVersion);

internal sealed record PublishProductVersionPreconditionResult(
    ProductVersion? Version,
    ProductCommandResult? CompletedResult);

public static class PublishProductVersionHandler
{
    public static async Task<ProductCommandResult> Handle(PublishProductVersion command, IDocumentSession session, IMessageContext messages, IOptions<ProductMetadataPublicationOptions> publication)
    {
        var stream = await session.Events.FetchForWriting<DepositProduct>(command.ProductId);
        var product = stream.Aggregate;
        var precondition = EvaluatePreconditions(product, command.ProductId, command.ProductVersion);
        if (precondition.CompletedResult is not null) return precondition.CompletedResult;
        product = product ?? throw new InvalidOperationException("Product precondition returned no product.");
        var version = precondition.Version ?? throw new InvalidOperationException("Product precondition returned no version.");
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
        await ProductDisplayMetadata.PublishAsync(product, version.Version, session, messages, publication.Value);
        return new(command.ProductId, version.Version);
    }

    internal static PublishProductVersionPreconditionResult EvaluatePreconditions(
        DepositProduct? product,
        Guid productId,
        int productVersion)
    {
        var version = product?.Versions.SingleOrDefault(v => v.Version == productVersion);
        if (product is null || version is null)
            return new(null, new(productId, Error: "Product version not found.", Status: 404));
        if (product.Retired)
            return new(null, new(productId, Error: "Product is retired.", Status: 409));
        if (version.Published)
            return new(null, new(productId, productVersion));
        if (product.Versions.Any(v => v.Published && v.Version > productVersion))
            return new(null, new(productId, Error: "Cannot publish an older version after a later one.", Status: 409));
        return new(version, null);
    }
}
