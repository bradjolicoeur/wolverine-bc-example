using System.Globalization;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public static class GetPeriodReadinessEndpoint
{
    [WolverineGet("/api/finance/periods/{periodId:guid}/readiness")]
    [Authorize(Policy = BankAuthentication.Policies.FinanceRead)]
    public static async Task<IResult> Get(Guid periodId, HttpContext http, BankTenantRegistry tenants,
        IDocumentStore store, TimeProvider clock, CancellationToken token)
    {
        if (!TryParse(http.Request.Query, out var query)) return Results.BadRequest(new { error = "Invalid period dates." });
        var tenant = tenants.ResolveTenant(http.User);
        if (tenant is null) return Results.Forbid();
        await using var session = store.QuerySession(tenant);
        return Results.Ok(await AccountingPeriodEvidence.ReadAsync(session, store, periodId,
            query!.PeriodStart, query.PeriodEnd, clock, token));
    }

    public static bool TryParse(IQueryCollection values, out PeriodReadinessQuery? query)
    {
        query = null;
        if (values.Count != 2 || values.Any(p => p.Value.Count != 1 || p.Key is not ("periodStart" or "periodEnd")) ||
            !DateOnly.TryParseExact(values["periodStart"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !DateOnly.TryParseExact(values["periodEnd"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)) return false;
        query = new(start, end);
        return query.IsValid();
    }
}
