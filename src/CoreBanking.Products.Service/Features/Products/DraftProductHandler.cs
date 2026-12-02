using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreBanking.Products.Service.Domain;
using Marten;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record DraftProduct(Guid ProductId, string Name, string? IdempotencyId, string? ProductType = null, string? FriendlyCode = null);
internal sealed record ProductDraftIdempotency(string Id, string Name, Guid ProductId, string? ProductType = null, string? FriendlyCode = null, string? RequestDigest = null);

public static class DraftProductHandler
{
    public static async Task<ProductCommandResult> Handle(DraftProduct command, IDocumentSession session, IMessageContext messages)
    {
        if (string.IsNullOrWhiteSpace(command.Name) || command.Name.Length > 120)
            return new(command.ProductId, Error: "A name of 1–120 characters is required.", Status: 400);
        if (command.IdempotencyId is not null)
        {
            var prior = await session.LoadAsync<ProductDraftIdempotency>(command.IdempotencyId);
            if (prior is not null)
            {
                var same = prior.RequestDigest is { } digest ? digest == RequestDigest(command) :
                    prior.Name == command.Name && prior.ProductType == command.ProductType && prior.FriendlyCode == command.FriendlyCode;
                return same ? new(prior.ProductId, Status: 201) :
                    new(command.ProductId, Error: "Idempotency-Key was already used for a different request.", Status: 409);
            }
        }
        if (!ProductDisplayMetadata.IsValid(command.ProductType, command.FriendlyCode))
            return new(command.ProductId, Error: ProductDisplayMetadata.ValidationError, Status: 400);
        if (!await ProductDisplayMetadata.ReserveAsync(session, command.ProductId, command.FriendlyCode!))
            return new(command.ProductId, Error: "Friendly code is already reserved.", Status: 409);
        if (command.IdempotencyId is not null)
            session.Insert(new ProductDraftIdempotency(command.IdempotencyId, command.Name, command.ProductId, command.ProductType, command.FriendlyCode, RequestDigest(command)));
        ProductCommandSupport.Audit(session, messages);
        session.Events.StartStream<DepositProduct>(command.ProductId, new ProductDrafted(command.Name),
            new ProductDisplayMetadataAssigned(command.ProductType!, command.FriendlyCode!, 1));
        return new(command.ProductId, Status: 201);
    }

    internal static string RequestDigest(DraftProduct command) =>
        Digest(JsonSerializer.Serialize(new[] { command.Name, command.ProductType, command.FriendlyCode }));

    internal static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
