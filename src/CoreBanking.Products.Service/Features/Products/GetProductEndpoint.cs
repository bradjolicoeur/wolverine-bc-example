using CoreBanking.Products.Service.Domain;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public sealed record GetProductResponse(Guid Id, string Name, bool Retired, IReadOnlyList<ProductVersion> Versions,
    string? ProductType, string? FriendlyCode, int MetadataRevision);

public static class GetProductEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/products/{productId}")]
    [Authorize(Policy = BankAuthentication.Policies.ProductRead)]
    public static async Task<IResult> Get(Guid productId, IQuerySession session, CancellationToken cancellationToken)
    {
        var product = await session.Events.AggregateStreamAsync<DepositProduct>(productId, token: cancellationToken);
        return product is null ? Results.NotFound() : Results.Ok(new GetProductResponse(product.Id, product.Name, product.Retired, product.Versions,
            product.ProductType, product.FriendlyCode, product.MetadataRevision));
    }
}
