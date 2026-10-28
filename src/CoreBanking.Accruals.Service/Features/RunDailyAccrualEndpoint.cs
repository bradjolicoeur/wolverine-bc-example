using System.Security.Cryptography;
using System.Text;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accruals.Service.Features;

public sealed record RunDailyAccrualRequest(
    DateOnly BusinessDate,
    string TimeZoneId,
    string RunKey,
    int CalculationVersion = 1);

public sealed record ArmDailyAccrualFaultRequest(DateOnly BusinessDate);

public sealed record RunDailyAccrualResponse(string RunKey, string Status);

public static class RunDailyAccrualEndpoint
{
    public static IResult Before(
        RunDailyAccrualRequest request, HttpContext http, BankTenantRegistry tenants)
    {
        var tenantId = http.Request.RouteValues["tenantId"]?.ToString() ?? string.Empty;
        var expected = $"{tenantId}:{request.BusinessDate:yyyy-MM-dd}:Daily:calc-v{request.CalculationVersion}";
        if (!string.Equals(tenants.ResolveTenant(http.User), tenantId, StringComparison.Ordinal))
            return Results.Forbid();
        return request.BusinessDate == default || request.TimeZoneId != AccrualDemoPolicy.TimeZoneId ||
               request.CalculationVersion != 1 || request.RunKey != expected ||
               tenants.FindByTenant(tenantId) is null
            ? Results.BadRequest(new { error = "Provide a provisioned tenant, explicit New York business date/time zone, calculation version 1, and the stable daily run key." })
            : WolverineContinue.Result();
    }

    [WolverinePost("/api/tenants/{tenantId}/accruals/daily")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(
        RunDailyAccrualRequest request,
        HttpContext http,
        IMessageContext messages)
    {
        var tenantId = http.Request.RouteValues["tenantId"]?.ToString() ?? string.Empty;
        if (!string.Equals(messages.TenantId, tenantId, StringComparison.Ordinal))
            return Results.Forbid();
        var correlationId = Guid.TryParse(messages.CorrelationId, out var correlation)
            ? correlation
            : Guid.NewGuid();
        var options = ScheduledBankDayHandler.Delivery(tenantId, request.RunKey);
        options.Headers["correlation_id"] = correlationId.ToString("D");
        options.Headers["initiator_actor"] = http.User.Identity?.Name ?? string.Empty;
        options.Headers["initiator_actor_id"] = http.User.FindFirst("sub")?.Value ?? string.Empty;
        options.Headers["initiator_issuer"] = http.User.FindFirst("iss")?.Value ?? string.Empty;
        await messages.PublishAsync(new StartDailyAccrual(
            tenantId, correlationId, request.BusinessDate, request.TimeZoneId, request.RunKey,
            request.CalculationVersion), options);
        return Results.Accepted(value: new RunDailyAccrualResponse(request.RunKey, "queued"));
    }
}
