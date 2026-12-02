using System.Globalization;
using CoreBanking.ServiceDefaults;
using Marten;
using Marten.Linq;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public static class GetAccountsByPartyEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/parties/{partyId:guid}/accounts")]
    [Authorize(Policy = BankAuthentication.Policies.AccountDirectoryRead)]
    public static async Task<IResult> Get(Guid partyId, IQuerySession session,
        HttpContext http, CancellationToken cancellationToken)
    {
        var page = int.TryParse(http.Request.Query["page"], out var parsedPage) ? parsedPage : 1;
        var pageSize = int.TryParse(http.Request.Query["pageSize"], out var parsedPageSize) ? parsedPageSize : 20;
        var query = new AccountDirectoryQuery(page, pageSize);
        if (partyId == Guid.Empty || !query.IsValid())
            return Results.BadRequest(new { error = "A non-empty partyId and page/pageSize within the supported range are required." });
        return Results.Ok(await ReadPageAsync(session, query, partyId, cancellationToken));
    }

    internal static async Task<AccountDirectoryPage<AccountDirectoryItem>> ReadPageAsync(
        IQuerySession session, AccountDirectoryQuery query, Guid? partyId, CancellationToken cancellationToken)
    {
        var (page, pageSize) = query;
        var accounts = session.Query<AccountDirectoryEntry>();
        var filtered = partyId.HasValue ? accounts.Where(x => x.PartyId == partyId.Value) : accounts;
        var total = await filtered.CountAsync(cancellationToken);
        var entries = await filtered.OrderBy(x => x.AccountReference).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);

        var labelIds = entries.Where(x => x.ProductId.HasValue && x.ProductVersion.HasValue)
            .Select(x => ProductVersionDisplayId(x.ProductId!.Value, x.ProductVersion!.Value))
            .Distinct(StringComparer.Ordinal).ToArray();
        IReadOnlyList<ProductVersionDisplay> labels = labelIds.Length == 0
            ? []
            : await session.Query<ProductVersionDisplay>().Where(x => labelIds.Contains(x.Id)).ToListAsync(cancellationToken);
        var byId = labels.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var items = entries.Select(entry =>
        {
            var product = entry.ProductId is { } productId && entry.ProductVersion is { } version &&
                          byId.TryGetValue(ProductVersionDisplayId(productId, version), out var label) && label.MetadataRevision > 0
                ? new ProductVersionDisplayLabel(label.Name, label.ProductType, label.FriendlyCode, label.MetadataRevision, "Available")
                : ProductVersionDisplayLabel.Pending;
            return new AccountDirectoryItem(entry.Id, entry.PartyId, OpenAccountEndpoint.FormatReference(entry.AccountReference),
                entry.AccountReference is null ? "Pending" : "Assigned", entry.Status, entry.Currency,
                entry.ProductId, entry.ProductVersion, product);
        }).ToArray();
        return new AccountDirectoryPage<AccountDirectoryItem>(items, page, pageSize, total,
            (long)page * pageSize < total, new AccountDirectoryFreshness(DateTimeOffset.UtcNow));
    }

    internal static string ProductVersionDisplayId(Guid productId, int productVersion) =>
        $"{productId:D}/{productVersion.ToString(CultureInfo.InvariantCulture)}";
}

public sealed record AccountReferenceBackfillResponse(string TenantId, string Status);

public static class AccountReferenceBackfillEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/accounts/display-references/backfill")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(IMessageContext messages,
        AccountReferenceBackfillService backfill, CancellationToken cancellationToken)
    {
        var tenantId = messages.TenantId;
        if (string.IsNullOrWhiteSpace(tenantId)) return Results.NotFound();
        await backfill.ReconcileTenantAsync(tenantId, cancellationToken);
        return Results.Ok(new AccountReferenceBackfillResponse(tenantId, "Complete"));
    }
}
