using System.Globalization;
using CoreBanking.Finance.Service.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public static class GetStatementsEndpoint
{
    [WolverineGet("/api/finance/accounts/{accountId:guid}/statements")]
    [Authorize(Policy = BankAuthentication.Policies.FinanceRead)]
    public static async Task<IResult> Get(Guid accountId, HttpContext http, BankTenantRegistry tenants,
        IDocumentStore store, TimeProvider clock, CancellationToken token)
    {
        if (!TryParse(http.Request.Query, out var query)) return Results.BadRequest(new { error = "Invalid statement paging." });
        var tenant = tenants.ResolveTenant(http.User);
        if (tenant is null) return Results.Forbid();
        await using var session = store.QuerySession(tenant);
        return Results.Ok(await ReadAsync(accountId, query!, session, store, clock, token));
    }

    public static bool TryParse(IQueryCollection values, out StatementCollectionQuery? query)
    {
        query = null;
        if (values.Any(p => p.Value.Count != 1 || p.Key is not ("page" or "pageSize"))) return false;
        var page = 1;
        var size = 20;
        if (values.ContainsKey("page") && !int.TryParse(values["page"], NumberStyles.None, CultureInfo.InvariantCulture, out page) ||
            values.ContainsKey("pageSize") && !int.TryParse(values["pageSize"], NumberStyles.None, CultureInfo.InvariantCulture, out size)) return false;
        query = new(page, size);
        return query.IsValid() && (long)(page - 1) * size <= int.MaxValue;
    }

    public static async Task<StatementCollectionPage<StatementCollectionItem>> ReadAsync(Guid accountId,
        StatementCollectionQuery query, IQuerySession session, IDocumentStore store, TimeProvider clock, CancellationToken token)
    {
        var progress = (await store.Advanced.AllProjectionProgress(session.TenantId, token))
            .SingleOrDefault(p => p.ShardName == nameof(StatementReadModel) + ":All");
        var source = session.Query<StatementReadModel>().Where(s => s.AccountId == accountId);
        var count = await source.CountAsync(token);
        var rows = await source.OrderByDescending(s => s.PeriodEnd).ThenByDescending(s => s.PeriodStart).ThenBy(s => s.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);
        var latest = await session.Events.QueryAllRawEvents().Where(e => e.EventTypeName == "statement_revision_issued_event")
            .OrderByDescending(e => e.Sequence).Take(1).ToListAsync(token);
        var target = latest.FirstOrDefault()?.Sequence ?? 0;
        var position = progress?.Sequence ?? 0;
        var now = clock.GetUtcNow();
        return new(rows.Select(s => new StatementCollectionItem(s.AccountId, s.Id, s.PeriodStart, s.PeriodEnd,
                s.CurrentRevision, s.ProjectionPosition, s.LastProjectedAt)
            { BalanceStatus = s.Balances is null ? "Unavailable" : "Available" }).ToArray(),
            query.Page, query.PageSize, count, (long)query.Page * query.PageSize < count,
            new(position, target, target == 0 || progress is not null && position >= target, now)
            { LastProjectionProgressUpdatedAt = progress?.LastUpdated,
              ProjectionProgressUpdateAgeSeconds = progress?.LastUpdated is { } at ? Math.Max(0, (now - at).TotalSeconds) : null });
    }
}
