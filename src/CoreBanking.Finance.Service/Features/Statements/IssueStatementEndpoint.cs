using CoreBanking.Finance.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Http;
using CoreBanking.Processes;
using Marten;

namespace CoreBanking.Finance.Service.Features;

public sealed record IssueStatementResponse(Guid StatementId, string Status);

public static class IssueStatementEndpoint
{
    [WolverinePost("/api/finance/statements")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(
        IssueStatementV1 request,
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
        if (request.ContractVersion != 1 || request.StatementId == Guid.Empty ||
            request.AccountId == Guid.Empty || request.ProductId == Guid.Empty || request.ProductVersion <= 0 ||
            request.PeriodStart == default || request.PeriodEnd < request.PeriodStart)
            return Results.BadRequest(new { error = "A valid tenant, account, product, statement id, and date range are required." });
        if (messages.TenantId != request.TenantId) return Results.Forbid();

        if (request.CorrelationId == Guid.Empty) return Results.BadRequest(new { error = "A stable correlationId is required." });
        return await ProcessAdmission.ExecuteAsync(http, tenants, request.TenantId, "statement-issue", request,
            store, runtime, async bus =>
            {
                var delivery = FinanceControlDelivery.For(request.TenantId, actor, subject, issuer);
                delivery.CorrelationId = request.CorrelationId.ToString("D");
                await bus.PublishAsync(request, delivery);
                return new IssueStatementResponse(request.StatementId, "queued");
            }, cancellationToken);
    }
}
