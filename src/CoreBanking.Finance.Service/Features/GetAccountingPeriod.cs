using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public sealed record GetAccountingPeriodResponse(
    string TenantId,
    Guid PeriodId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTimeOffset ClosedAt,
    long EventWatermark,
    long TrialBalanceWatermark);

public static class GetAccountingPeriodEndpoint
{
    [WolverineGet("/api/finance/periods/{periodId:guid}")]
    [Authorize(Policy = BankAuthentication.Policies.FinanceRead)]
    public static async Task<IResult> Get(
        Guid periodId,
        HttpContext http,
        BankTenantRegistry tenants,
        IDocumentStore store,
        CancellationToken cancellationToken)
    {
        var tenantId = tenants.ResolveTenant(http.User);
        if (tenantId is null) return Results.Forbid();
        await using var session = store.QuerySession(tenantId);
        var period = await session.Events.AggregateStreamAsync<AccountingPeriod>(
            periodId, token: cancellationToken);
        if (period is not { IsClosed: true } || period.TenantId != tenantId)
            return Results.NotFound();
        return Results.Ok(new GetAccountingPeriodResponse(
            period.TenantId, period.Id, period.PeriodStart, period.PeriodEnd, period.ClosedAt,
            period.EventWatermark, period.TrialBalanceWatermark));
    }
}
