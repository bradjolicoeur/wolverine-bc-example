using CoreBanking.Accounts.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record AccountBrowseBalance(
    Guid AccountId, decimal CurrentBalance, string Currency, string Status,
    long StreamVersion, long ProjectionPosition);

public sealed record AccountBrowseItem(AccountDirectoryItem Account, AccountBrowseBalance? Balance);

public sealed record AccountBrowseFreshness(DateTimeOffset CheckedAt)
{
    public string Kind => "async";
}

public sealed record AccountBrowsePage(
    IReadOnlyList<AccountBrowseItem> Items, int Page, int PageSize, int TotalItems,
    bool HasNextPage, AccountBrowseFreshness Freshness);

public static class GetAccountsEndpoint
{
    public static ProblemDetails Validate(HttpContext http) =>
        TryQuery(http, out _) ? WolverineContinue.NoProblems : new ProblemDetails
        {
            Status = 400, Detail = "Only page (1-1000000) and pageSize (1-100) are supported."
        };

    [WolverineGet("/api/tenants/{tenantId}/accounts")]
    [Authorize(Policy = BankAuthentication.Policies.AccountDirectoryRead)]
    public static async Task<AccountBrowsePage> Get(
        IQuerySession session, HttpContext http, CancellationToken cancellationToken)
    {
        if (!TryQuery(http, out var query))
            throw new InvalidOperationException("The account browse query must be validated before reading.");
        var page = await GetAccountsByPartyEndpoint.ReadPageAsync(session, query, null, cancellationToken);
        var ids = page.Items.Select(x => x.AccountId).ToArray();
        var balances = ids.Length == 0 ? [] : await session.Query<AccountBalanceReadModel>()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new AccountBrowseBalance(x.Id, x.CurrentBalance, x.Currency, x.Status,
                x.StreamVersion, x.ProjectionPosition))
            .ToListAsync(cancellationToken);
        var byId = balances.ToDictionary(x => x.AccountId);
        return new AccountBrowsePage(
            page.Items.Select(x => new AccountBrowseItem(x, byId.GetValueOrDefault(x.AccountId))).ToArray(),
            page.Page, page.PageSize, page.TotalItems, page.HasNextPage,
            new AccountBrowseFreshness(page.Freshness.CheckedAt));
    }

    private static bool TryQuery(HttpContext http, out AccountDirectoryQuery query)
    {
        query = new();
        if (http.Request.Query.Any(x => x.Key is not ("page" or "pageSize") || x.Value.Count != 1))
            return false;
        var page = 1;
        var size = 20;
        if (http.Request.Query.TryGetValue("page", out var p) && !int.TryParse(p, out page) ||
            http.Request.Query.TryGetValue("pageSize", out var s) && !int.TryParse(s, out size))
            return false;
        query = new(page, size);
        return query.IsValid() && page <= 1_000_000;
    }
}
