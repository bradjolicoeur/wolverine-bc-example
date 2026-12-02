using System.Globalization;
using CoreBanking.Products.Service.Domain;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public static class GetProductCatalogEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/products/catalog")]
    [Authorize(Policy = BankAuthentication.Policies.ProductRead)]
    public static async Task<IResult> Get(HttpContext http, IQuerySession session, IDocumentStore store,
        CancellationToken cancellationToken)
    {
        if (!TryParse(http.Request.Query, out var query))
            return Results.BadRequest(new { error = "Invalid catalog filter or paging." });
        return Results.Ok(await ReadAsync(query!, session, store, cancellationToken));
    }

    public static bool TryParse(IQueryCollection values, out ProductCatalogQuery? query)
    {
        query = null;
        if (values.Any(pair => pair.Value.Count != 1 || pair.Key is not ("status" or "query" or "page" or "pageSize"))) return false;
        var statusText = values["status"].FirstOrDefault() ?? "all";
        var status = statusText switch { "all" => ProductCatalogStatus.All, "draft" => ProductCatalogStatus.Draft,
            "published" => ProductCatalogStatus.Published, "retired" => ProductCatalogStatus.Retired, _ => (ProductCatalogStatus)(-1) };
        var page = 1;
        var pageSize = 20;
        if (values.ContainsKey("page") && !int.TryParse(values["page"], NumberStyles.None, CultureInfo.InvariantCulture, out page) ||
            values.ContainsKey("pageSize") && !int.TryParse(values["pageSize"], NumberStyles.None, CultureInfo.InvariantCulture, out pageSize)) return false;
        query = new(status, values["query"].FirstOrDefault()?.Trim(), page, pageSize);
        return query.IsValid() && (long)(page - 1) * pageSize <= int.MaxValue;
    }

    public static async Task<ProductCatalogPage<ProductCatalogItem>> ReadAsync(ProductCatalogQuery query,
        IQuerySession session, IDocumentStore store, CancellationToken cancellationToken)
    {
        // Observe progress before the rows: a daemon commit after a stale row read must
        // not let that earlier read claim the newer projection position.
        var progress = (await store.Advanced.AllProjectionProgress(session.TenantId, cancellationToken))
            .SingleOrDefault(p => p.ShardName == "DepositProduct:All");
        var products = session.Query<DepositProduct>().AsQueryable();
        products = query.Status switch
        {
            ProductCatalogStatus.Retired => products.Where(p => p.Retired),
            ProductCatalogStatus.Draft => products.Where(p => !p.Retired && !p.Versions.Any(v => v.Published)),
            ProductCatalogStatus.Published => products.Where(p => !p.Retired && p.Versions.Any(v => v.Published)),
            _ => products
        };
        if (query.Query is { } text)
        {
            var normalized = text.ToUpperInvariant();
            products = products.Where(p => p.SearchName.Contains(normalized) ||
                (p.FriendlyCode != null && p.FriendlyCode.Contains(normalized)));
        }
        var total = await products.CountAsync(cancellationToken);
        var page = await products.OrderBy(p => p.SearchName).ThenBy(p => p.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var items = page.Select(ToItem).ToArray();
        // Filter in SQL: unrelated context-local events are not catalog freshness targets.
        var relevant = await session.Events.QueryAllRawEvents().Where(e =>
            e.EventTypeName == "product_drafted" || e.EventTypeName == "product_display_metadata_assigned" ||
            e.EventTypeName == "product_terms_defined" || e.EventTypeName == "product_version_published" ||
            e.EventTypeName == "product_retired").OrderByDescending(e => e.Sequence).Take(1).ToListAsync(cancellationToken);
        var target = relevant.FirstOrDefault()?.Sequence ?? 0;
        var position = progress?.Sequence ?? 0;
        var checkedAt = DateTimeOffset.UtcNow;
        return new(items, query.Page, query.PageSize, total, (long)query.Page * query.PageSize < total,
            new(position, target, target == 0 || progress is not null && position >= target, checkedAt)
            {
                LastProjectionProgressUpdatedAt = progress?.LastUpdated,
                ProjectionProgressUpdateAgeSeconds = progress?.LastUpdated is { } updated
                    ? Math.Max(0, (checkedAt - updated).TotalSeconds) : null
            });
    }

    public static ProductCatalogItem ToItem(DepositProduct product) => new(product.Id, product.Name,
        product.ProductType, product.FriendlyCode, product.Retired,
        product.Retired ? "Retired" : product.Versions.Any(v => v.Published) ? "Published" : "Draft",
        product.Versions.OrderBy(v => v.Version).Select(v => new ProductCatalogVersion(v.Version, v.Published,
            v.Terms.EffectiveFrom, v.Terms.Currency, v.Terms.AnnualInterestRate)).ToArray(),
        product.Versions.Where(v => v.Published).Select(v => (int?)v.Version).Max(),
        product.Versions.Any(v => !v.Published));
}
