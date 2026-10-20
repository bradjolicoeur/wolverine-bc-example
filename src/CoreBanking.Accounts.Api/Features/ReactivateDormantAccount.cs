using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record ReactivateDormantAccountRequest(string? ReasonCode, DateOnly BusinessDate);

public static class ReactivateDormantAccountEndpoint
{
    public static IResult Before(Guid accountId, ReactivateDormantAccountRequest request) =>
        AccountLifecycleValidation.Validate(accountId, request.ReasonCode, request.BusinessDate)
        ?? WolverineContinue.Result();

    [WolverinePost("/api/accounts/{accountId}/reactivate")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<IResult> Post(
        Guid accountId,
        ReactivateDormantAccountRequest request,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var outcome = await AccountLifecycleCommand.Execute(
            accountId, AccountLifecycleOperation.Reactivate, request.ReasonCode!,
            request.BusinessDate, http, session, messages, cancellationToken);
        return outcome.Failure == AccountLifecycleFailure.None
            ? Results.NoContent()
            : AccountLifecycleCommand.FailureResult(outcome);
    }
}
