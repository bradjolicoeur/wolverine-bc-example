using CoreBanking.Accruals.Contracts;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Runtime;
using CoreBanking.Processes;
using Marten;

namespace CoreBanking.Accruals.Service.Features;

public sealed record TriggerMonthEndCapitalizationRequest(DateOnly BusinessDate, Guid? CorrelationId = null);

public sealed record TriggerMonthEndCapitalizationResponse(
    Guid PeriodId, string RunKey, DateOnly BusinessDate, string Status);

public static class TriggerMonthEndCapitalizationEndpoint
{
    public static RouteHandlerBuilder MapDevelopmentMonthEndCapitalizationEndpoint(
        this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/dev/tenants/{tenantId}/accruals/month-end", Post)
            .RequireAuthorization(BankAuthentication.Policies.Operations);

    public static async Task<IResult> Post(
        string tenantId,
        TriggerMonthEndCapitalizationRequest request,
        HttpContext http,
        BankTenantRegistry tenants,
        TimeProvider timeProvider,
        IHostEnvironment environment,
        IDocumentStore store,
        IWolverineRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment()) return Results.NotFound();
        var resolvedTenant = tenants.ResolveTenant(http.User);
        if (!string.Equals(resolvedTenant, tenantId, StringComparison.Ordinal) ||
            tenants.FindByTenant(tenantId) is null)
            return Results.Forbid();

        var actor = http.User.Identity?.Name;
        var subject = http.User.FindFirst("sub")?.Value;
        var issuer = http.User.FindFirst("iss")?.Value;
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(subject) ||
            !tenants.IsKnown(tenantId, issuer))
            return Results.Forbid();

        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(AccrualDemoPolicy.TimeZoneId);
        var currentBusinessDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), timeZone).DateTime);
        if (request.BusinessDate == default ||
            request.BusinessDate.Day != DateTime.DaysInMonth(request.BusinessDate.Year, request.BusinessDate.Month) ||
            request.BusinessDate > currentBusinessDate)
            return Results.BadRequest(new
            {
                error = "Provide a completed calendar month-end business date in the configured New York business timezone."
            });

        var calculationVersion = PeriodCapitalizationIdentity.CalculationVersion;
        var rootRunKey = PeriodCapitalizationIdentity.RootRunKey(
            tenantId, request.BusinessDate, calculationVersion);
        if (request.CorrelationId == Guid.Empty) return Results.BadRequest(new { error = "correlationId must be non-empty." });
        return await ProcessAdmission.ExecuteAsync(http, tenants, tenantId, "month-end-capitalization", request,
            store, runtime, async bus =>
        {
            var correlationId = request.CorrelationId ?? AccrualIdentity.StableGuid(rootRunKey);
            var periodId = PeriodCapitalizationIdentity.PeriodId(rootRunKey);
            var options = ScheduledBankDayHandler.Delivery(tenantId, rootRunKey);
            options.CorrelationId = correlationId.ToString("D");
            options.Headers["initiator_actor"] = actor;
            options.Headers["initiator_actor_id"] = subject;
            options.Headers["initiator_issuer"] = issuer!;

            await bus.PublishAsync(new RunPeriodCapitalization(
                tenantId, correlationId, request.BusinessDate, AccrualDemoPolicy.TimeZoneId,
                rootRunKey, calculationVersion), options);

            return new TriggerMonthEndCapitalizationResponse(
                periodId, rootRunKey, request.BusinessDate, "queued");
        }, cancellationToken);
    }
}
