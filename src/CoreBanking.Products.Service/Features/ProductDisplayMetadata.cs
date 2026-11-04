using CoreBanking.Products.Contracts.V1;
using CoreBanking.Products.Service.Domain;
using Marten;
using Microsoft.Extensions.Options;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record ProductCodeReservation(string Id, Guid ProductId);

public sealed class ProductMetadataPublicationOptions
{
    // Keep off unless the Accounts metadata consumer and publisher identity validation are deployed.
    public bool Enabled { get; set; }
}

public static class ProductDisplayMetadata
{
    public const string ValidationError = "ProductType must be Checking or Savings and FriendlyCode must be 2–20 uppercase letters, digits or hyphens.";

    public static bool IsValid(string? productType, string? friendlyCode) =>
        productType is "Checking" or "Savings" && friendlyCode is { Length: >= 2 and <= 20 } &&
        friendlyCode.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-');

    public static async Task<bool> ReserveAsync(IDocumentSession session, Guid productId, string code)
    {
        var reservation = await session.LoadAsync<ProductCodeReservation>(code);
        if (reservation is not null) return reservation.ProductId == productId;
        // Insert, never upsert: the tenant-local primary key arbitrates concurrent claims.
        session.Insert(new ProductCodeReservation(code, productId));
        return true;
    }

    public static Task PublishAsync(DepositProduct product, int version, IDocumentSession session,
        IMessageContext messages, ProductMetadataPublicationOptions options) =>
        options.Enabled ? messages.PublishAsync(new ProductDisplayMetadataPublishedV1(session.TenantId,
            ProductCommandSupport.Correlation(messages), product.Id, version, product.Name,
            product.ProductType, product.FriendlyCode, product.MetadataRevision), new DeliveryOptions
            {
                TenantId = session.TenantId,
                Headers = { ["publisher"] = "CoreBanking.Products.Service",
                    ["source_event_id"] = $"{product.Id:D}/{version}" }
            }).AsTask() : Task.CompletedTask;
}

public sealed record AssignProductDisplayMetadata(Guid ProductId, string ProductType, string FriendlyCode);

public static class AssignProductDisplayMetadataHandler
{
    public static async Task<ProductCommandResult> Handle(AssignProductDisplayMetadata command,
        IDocumentSession session, IMessageContext messages, IOptions<ProductMetadataPublicationOptions> publication)
    {
        if (!ProductDisplayMetadata.IsValid(command.ProductType, command.FriendlyCode))
            return new(command.ProductId, Error: ProductDisplayMetadata.ValidationError, Status: 400);
        var stream = await session.Events.FetchForWriting<DepositProduct>(command.ProductId);
        var product = stream.Aggregate;
        if (product is null) return new(command.ProductId, Error: "Product not found.", Status: 404);
        if (product.MetadataRevision > 0 &&
            (product.ProductType != command.ProductType || product.FriendlyCode != command.FriendlyCode))
            return new(command.ProductId, Error: "Display metadata is already assigned; backfill cannot replace it.", Status: 409);
        if (!await ProductDisplayMetadata.ReserveAsync(session, command.ProductId, command.FriendlyCode))
            return new(command.ProductId, Error: "Friendly code is already reserved.", Status: 409);
        if (product.MetadataRevision > 0) return new(command.ProductId);
        ProductCommandSupport.Audit(session, messages);
        var assigned = new ProductDisplayMetadataAssigned(command.ProductType, command.FriendlyCode, 1);
        stream.AppendOne(assigned);
        // Publish from a separate value; never mutate Marten's identity-mapped aggregate.
        var display = new DepositProduct { Id = product.Id, Name = product.Name };
        display.Apply(assigned);
        foreach (var version in product.Versions.Where(v => v.Published))
            await ProductDisplayMetadata.PublishAsync(display, version.Version, session, messages, publication.Value);
        return new(command.ProductId);
    }
}

public sealed record RepublishProductDisplayMetadata(Guid ProductId);

public static class RepublishProductDisplayMetadataHandler
{
    public static async Task<ProductCommandResult> Handle(RepublishProductDisplayMetadata command,
        IDocumentSession session, IMessageContext messages, IOptions<ProductMetadataPublicationOptions> publication)
    {
        if (!publication.Value.Enabled)
            return new(command.ProductId, Error: "Metadata publication is disabled until the Accounts consumer is deployed.", Status: 409);
        // A locked stream makes rollout replay and assignment/publication observe a coherent revision.
        var stream = await session.Events.FetchForExclusiveWriting<DepositProduct>(command.ProductId);
        var product = stream.Aggregate;
        if (product is null) return new(command.ProductId, Error: "Product not found.", Status: 404);
        foreach (var version in product.Versions.Where(v => v.Published))
            await ProductDisplayMetadata.PublishAsync(product, version.Version, session, messages, publication.Value);
        return new(command.ProductId);
    }
}
