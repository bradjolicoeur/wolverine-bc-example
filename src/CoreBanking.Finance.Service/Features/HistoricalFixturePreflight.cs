using CoreBanking.ServiceDefaults;
using Marten;

namespace CoreBanking.Finance.Service.Features;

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
        await using var session = store.QuerySession(tenantId);
        var events = await session.Events.QueryAllRawEvents()
            .Where(x => x.EventTypeName == "accounting_period_closed_event").Take(1001).ToListAsync(token);
        var start = new DateOnly(2026, 10, 1);
        var end = new DateOnly(2026, 10, 31);
        return Results.Ok(new
        {
            environment = environment.EnvironmentName, tenantId, truncated = events.Count == 1001,
            closes = events.Select(x => (AccountingPeriodClosedEvent)x.Data)
                .Where(x => x.PeriodStart <= end && x.PeriodEnd >= start)
        });
    }
}
