using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record CloseAccountRequest(string? ReasonCode, DateOnly BusinessDate);

public static class CloseAccountEndpoint
{
    public static IResult Before(Guid accountId, CloseAccountRequest request) =>
        AccountLifecycleValidation.Validate(accountId, request.ReasonCode, request.BusinessDate)
        ?? WolverineContinue.Result();

    [WolverinePost("/api/accounts/{accountId}/close")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<IResult> Post(
        Guid accountId,
        CloseAccountRequest request,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var outcome = await AccountLifecycleCommand.Execute(
            accountId, AccountLifecycleOperation.Close, request.ReasonCode!,
            request.BusinessDate, http, session, messages, cancellationToken);
        return outcome.Failure == AccountLifecycleFailure.None
            ? Results.NoContent()
            : AccountLifecycleCommand.FailureResult(outcome);
    }
}
