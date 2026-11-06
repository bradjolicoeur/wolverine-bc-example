using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;

namespace CoreBanking.Accruals.Service.Features;

public static class HistoricalFixturePreflight
{
    public static void MapHistoricalFixturePreflight(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/dev/tenants/{tenantId}/portal-history/preflight", Read)
            .RequireAuthorization(BankAuthentication.Policies.Operations);

    private static async Task<IResult> Read(string tenantId, HttpContext http, BankTenantRegistry tenants,
        IDocumentStore store, IHostEnvironment environment, CancellationToken token)
    {
        if (!environment.IsDevelopment()) return Results.NotFound();
        if (tenants.ResolveTenant(http.User) != tenantId) return Results.Forbid();
        var start = new DateOnly(2026, 10, 1);
        var end = new DateOnly(2026, 10, 31);
        await using var session = store.QuerySession(tenantId);
        var locks = await session.Query<AccrualDateRunLock>()
            .Where(x => x.BusinessDate >= start && x.BusinessDate <= end).Take(1001).ToListAsync(token);
        var accounts = await session.Query<AccrualAccountSnapshot>()
            .Where(x => x.OpeningBusinessDate <= end).Take(1001).ToListAsync(token);
        var batches = new List<AccrualBatch>();
        foreach (var runLock in locks.Where(x => x.RunType != "Capitalization"))
        {
            var batch = await session.Events.AggregateStreamAsync<AccrualBatch>(runLock.BatchId, token: token);
            if (batch is not null) batches.Add(batch);
        }
        var periodId = PeriodCapitalizationIdentity.PeriodId(
            PeriodCapitalizationIdentity.RootRunKey(tenantId, end, 1));
        var capitalization = await session.Events.AggregateStreamAsync<CapitalizationBatch>(periodId, token: token);
        return Results.Ok(new
        {
            environment = environment.EnvironmentName, tenantId, periodId,
            truncated = locks.Count == 1001 || accounts.Count == 1001,
            locks, batches, capitalization,
            accounts = accounts.Select(x => new { x.Id, x.OpeningBusinessDate, x.OpeningBalance, x.Status, x.Currency, x.Terms })
        });
    }
}
