using CoreBanking.Finance.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Http;
using CoreBanking.Processes;
using Marten;

namespace CoreBanking.Finance.Service.Features;

public sealed record CloseAccountingPeriodResponse(Guid PeriodId, string Status);

public static class CloseAccountingPeriodEndpoint
{
    [WolverinePost("/api/finance/periods/close")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(
        CloseAccountingPeriodV1 request,
        HttpContext http,
        BankTenantRegistry tenants,
        IMessageContext messages,
        IDocumentStore store,
        IWolverineRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (!FinanceControlDelivery.TryResolveActor(
                http, tenants, request.TenantId, out var actor, out var subject, out var issuer))
            return Results.Forbid();
        if (request.ContractVersion != 1 || request.PeriodId == Guid.Empty ||
            request.PeriodStart == default || request.PeriodEnd < request.PeriodStart ||
            request.PeriodEnd.Day != DateTime.DaysInMonth(request.PeriodEnd.Year, request.PeriodEnd.Month))
            return Results.BadRequest(new { error = "A valid period ending on the month's final day is required." });
        if (messages.TenantId != request.TenantId) return Results.Forbid();

        if (request.CorrelationId == Guid.Empty) return Results.BadRequest(new { error = "A stable correlationId is required." });
        return await ProcessAdmission.ExecuteAsync(http, tenants, request.TenantId, "period-close", request,
            store, runtime, async bus =>
            {
                var delivery = FinanceControlDelivery.For(request.TenantId, actor, subject, issuer);
                delivery.CorrelationId = request.CorrelationId.ToString("D");
                await bus.PublishAsync(request, delivery);
                return new CloseAccountingPeriodResponse(request.PeriodId, "queued");
            }, cancellationToken);
    }
}
