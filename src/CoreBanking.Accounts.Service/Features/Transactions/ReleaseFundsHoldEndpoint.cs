using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record ReleaseFundsHoldRequest(string? Currency, DateOnly BusinessDate);
public sealed record ReleaseFundsHoldResponse(Guid TransactionId, Guid HoldId);

public static class ReleaseFundsHoldEndpoint
{
    public static IResult Before(Guid holdId, ReleaseFundsHoldRequest request)
    {
        if (holdId == Guid.Empty)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["holdId"] = ["HoldId must be a non-empty GUID."]
            });
        return AccountTransactionValidation.ValidateCurrencyAndDate(request.Currency, request.BusinessDate)
            ?? WolverineContinue.Result();
    }

    [WolverinePost("/api/accounts/{accountId}/holds/{holdId}/release")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<IResult> Post(
        Guid accountId,
        Guid holdId,
        ReleaseFundsHoldRequest request,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var outcome = await AccountTransactionCommand.Execute(
            accountId,
            AccountTransactionOperation.ReleaseHold,
            null,
            request.Currency!,
            request.BusinessDate,
            holdId,
            http,
            session,
            messages,
            cancellationToken);
        return outcome.Failure == AccountTransactionFailure.None
            ? Results.Ok(new ReleaseFundsHoldResponse(outcome.TransactionId, holdId))
            : AccountTransactionCommand.FailureResult(outcome);
    }
}
