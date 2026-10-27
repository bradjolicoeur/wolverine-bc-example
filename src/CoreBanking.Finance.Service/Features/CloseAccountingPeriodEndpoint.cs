using CoreBanking.Finance.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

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

        var correlationId = Guid.TryParse(messages.CorrelationId, out var parsed) && parsed != Guid.Empty
            ? parsed
            : request.CorrelationId != Guid.Empty ? request.CorrelationId : Guid.NewGuid();
        var command = request with { CorrelationId = correlationId };
        await messages.PublishAsync(command, FinanceControlDelivery.For(request.TenantId, actor, subject, issuer));
        return Results.Accepted(value: new CloseAccountingPeriodResponse(request.PeriodId, "queued"));
    }
}
