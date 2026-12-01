using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record MarkAccountDormantRequest(string? ReasonCode, DateOnly BusinessDate);

public static class MarkAccountDormantEndpoint
{
    public static IResult Before(Guid accountId, MarkAccountDormantRequest request) =>
        AccountLifecycleValidation.Validate(accountId, request.ReasonCode, request.BusinessDate)
        ?? WolverineContinue.Result();

    [WolverinePost("/api/accounts/{accountId}/dormancy")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<IResult> Post(
        Guid accountId,
        MarkAccountDormantRequest request,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var outcome = await AccountLifecycleCommand.Execute(
            accountId, AccountLifecycleOperation.MarkDormant, request.ReasonCode!,
            request.BusinessDate, http, session, messages, cancellationToken);
        return outcome.Failure == AccountLifecycleFailure.None
            ? Results.NoContent()
            : AccountLifecycleCommand.FailureResult(outcome);
    }
}
