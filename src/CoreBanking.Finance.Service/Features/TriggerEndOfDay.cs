using CoreBanking.Finance.Contracts;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Http;
using CoreBanking.Processes;
using Marten;

namespace CoreBanking.Finance.Service.Features;

public sealed record TriggerEndOfDayRequest(string TenantId, Guid? CorrelationId = null);
public sealed record TriggerEndOfDayResponse(Guid JobId, string TenantId, bool Accepted);

public static class TriggerEndOfDayEndpoint
{
    [WolverinePost("/api/ops/eod")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(
        TriggerEndOfDayRequest request,
        HttpContext http,
        BankTenantRegistry tenants,
        IFinanceJobsIdentityProvider serviceIdentity,
        IDocumentStore store,
        IWolverineRuntime runtime,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var tenantId = tenants.ResolveTenant(http.User);
        if (tenantId is null || !string.Equals(tenantId, request.TenantId, StringComparison.Ordinal))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var bank = tenants.FindByTenant(tenantId);
        if (bank is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var actor = http.User.Identity?.Name;
        var subject = http.User.FindFirst("sub")?.Value;
        var issuer = http.User.FindFirst("iss")?.Value;
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(subject) ||
            !tenants.IsKnown(tenantId, issuer))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (request.CorrelationId == Guid.Empty) return Results.BadRequest(new { error = "correlationId must be non-empty." });
        return await ProcessAdmission.ExecuteAsync(http, tenants, tenantId, "eod", request, store, runtime, async bus =>
        {
            var service = await serviceIdentity.AcquireAsync(bank, cancellationToken);
            var jobId = Guid.NewGuid();
            var correlationId = request.CorrelationId?.ToString("D") ?? jobId.ToString("D");
            await bus.PublishAsync(new EndOfDayRunRequested(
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

            return new TriggerEndOfDayResponse(jobId, tenantId, true);
        }, cancellationToken);
    }
}
