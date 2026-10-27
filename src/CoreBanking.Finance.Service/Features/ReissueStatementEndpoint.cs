using CoreBanking.Finance.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public static class ReissueStatementEndpoint
{
    [WolverinePost("/api/finance/statements/reissue")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(
        ReissueStatementV1 request,
        HttpContext http,
        BankTenantRegistry tenants,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        if (!FinanceControlDelivery.TryResolveActor(
                http, tenants, request.TenantId, out var actor, out var subject, out var issuer))
            return Results.Forbid();
        if (request.ContractVersion != 1 || request.StatementId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 256)
            return Results.BadRequest(new { error = "A statement id and bounded correction reason are required." });
        if (messages.TenantId != request.TenantId) return Results.Forbid();

        var correlationId = Guid.TryParse(messages.CorrelationId, out var parsed) && parsed != Guid.Empty
            ? parsed
            : request.CorrelationId != Guid.Empty ? request.CorrelationId : Guid.NewGuid();
        var command = request with { CorrelationId = correlationId };
        await messages.PublishAsync(command, FinanceControlDelivery.For(request.TenantId, actor, subject, issuer));
        return Results.Accepted(value: new IssueStatementResponse(request.StatementId, "reissue-queued"));
    }
}
