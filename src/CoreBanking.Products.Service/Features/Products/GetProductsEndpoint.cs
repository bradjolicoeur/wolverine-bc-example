using System.Globalization;
using CoreBanking.Products.Service.Persistence;
using CoreBanking.Products.Service.Domain;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public static class GetProductsEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/products")]
    [Authorize(Policy = BankAuthentication.Policies.ProductRead)]
    public static async Task<IResult> Get(HttpContext http, IQuerySession session, CancellationToken cancellationToken)
    {
        if (!DateOnly.TryParseExact(http.Request.Query["asOf"], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || date == default)
            return Results.BadRequest(new { error = "An explicit asOf bank business date (yyyy-MM-dd) is required." });
        var products = await session.Query<DepositProduct>().Where(p => !p.Retired).ToListAsync(cancellationToken);
        var versions = products.SelectMany(product => product.Versions
            .Where(version => version.Published && version.Terms.EffectiveFrom <= date)
            .OrderByDescending(version => version.Version).Take(1)
            .Select(version => new ProductVersionDocument(ProductCatalog.VersionId(product.Id, version.Version),
                product.Id, product.Name, version.Version, version.Terms, true, false)
                { ProductType = product.ProductType, FriendlyCode = product.FriendlyCode }));
        return Results.Ok(versions.OrderBy(v => v.Name).ThenBy(v => v.ProductId).ToArray());
    }
}
