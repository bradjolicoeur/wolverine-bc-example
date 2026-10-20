using System.Security.Cryptography;
using System.Text;
using CoreBanking.Products.Service.Domain;
using Marten;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record DraftProduct(Guid ProductId, string Name, string? IdempotencyId);
internal sealed record ProductDraftIdempotency(string Id, string Name, Guid ProductId);

public static class DraftProductHandler
{
    public static async Task<ProductCommandResult> Handle(DraftProduct command, IDocumentSession session, IMessageContext messages)
    {
        if (string.IsNullOrWhiteSpace(command.Name) || command.Name.Length > 120)
            return new(command.ProductId, Error: "A name of 1–120 characters is required.", Status: 400);
        if (command.IdempotencyId is not null)
        {
            var prior = await session.LoadAsync<ProductDraftIdempotency>(command.IdempotencyId);
            if (prior is not null) return prior.Name == command.Name
                ? new(prior.ProductId, Status: 201)
                : new(command.ProductId, Error: "Idempotency-Key was already used for a different request.", Status: 409);
            session.Store(new ProductDraftIdempotency(command.IdempotencyId, command.Name, command.ProductId));
        }
        ProductCommandSupport.Audit(session, messages);
        session.Events.StartStream<DepositProduct>(command.ProductId, new ProductDrafted(command.Name));
        return new(command.ProductId, Status: 201);
    }

    internal static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
