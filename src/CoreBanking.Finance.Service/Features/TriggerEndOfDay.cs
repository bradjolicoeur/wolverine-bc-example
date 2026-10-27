using CoreBanking.Finance.Contracts;
using System.Security.Claims;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public sealed record TriggerEndOfDayRequest(string TenantId);
public sealed record TriggerEndOfDayResponse(Guid JobId, string TenantId, bool Accepted);

public static class TriggerEndOfDayEndpoint
{
    [WolverinePost("/api/ops/eod")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(
        TriggerEndOfDayRequest request,
        HttpContext http,
        BankTenantRegistry tenants,
        FinanceJobsIdentityProvider serviceIdentity,
        IMessageContext messages,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var tenantId = tenants.ResolveTenant(http.User);
        if (tenantId is null || !string.Equals(tenantId, request.TenantId, StringComparison.Ordinal))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var bank = tenants.FindByTenant(tenantId);
        if (bank is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var service = await serviceIdentity.AcquireAsync(bank, cancellationToken);
        var actor = http.User.Identity?.Name;
        var subject = http.User.FindFirst("sub")?.Value;
        var issuer = http.User.FindFirst("iss")?.Value;
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(subject) ||
            !tenants.IsKnown(tenantId, issuer))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var jobId = Guid.NewGuid();
        var correlationId = messages.CorrelationId ?? http.TraceIdentifier;
        await messages.PublishAsync(new EndOfDayRunRequested(
            jobId, tenantId, timeProvider.GetUtcNow(), service.ClientId, service.SubjectId, service.Issuer,
            actor, subject, issuer!), new DeliveryOptions
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            Headers =
            {
                ["actor_kind"] = "service",
                ["service_actor_id"] = service.ClientId,
                ["service_subject_id"] = service.SubjectId,
                ["service_issuer"] = service.Issuer,
                ["tenant_id"] = tenantId,
                ["initiator_actor"] = actor,
                ["initiator_actor_id"] = subject,
                ["initiator_issuer"] = issuer!,
                ["publisher"] = "CoreBanking.Finance.Service",
                ["causation_id"] = http.TraceIdentifier
            }
        });

        return Results.Accepted($"/api/ops/eod/{jobId:D}", new TriggerEndOfDayResponse(jobId, tenantId, true));
    }
}
