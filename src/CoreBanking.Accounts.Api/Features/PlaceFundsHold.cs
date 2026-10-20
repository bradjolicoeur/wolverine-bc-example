using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record PlaceFundsHoldRequest(Guid HoldId, decimal Amount, string? Currency, DateOnly BusinessDate);
public sealed record PlaceFundsHoldResponse(Guid TransactionId, Guid HoldId);

public static class PlaceFundsHoldEndpoint
{
    public static IResult Before(PlaceFundsHoldRequest request)
    {
        if (request.HoldId == Guid.Empty)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.HoldId)] = ["HoldId must be a non-empty GUID."]
            });
        return AccountTransactionValidation.Validate(request.Amount, request.Currency, request.BusinessDate)
            ?? WolverineContinue.Result();
    }

    [WolverinePost("/api/accounts/{accountId}/holds")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<IResult> Post(
        Guid accountId,
        PlaceFundsHoldRequest request,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var outcome = await AccountTransactionCommand.Execute(
            accountId,
            AccountTransactionOperation.PlaceHold,
            request.Amount,
            request.Currency!,
            request.BusinessDate,
            request.HoldId,
            http,
            session,
            messages,
            cancellationToken);
        return outcome.Failure == AccountTransactionFailure.None
            ? Results.Ok(new PlaceFundsHoldResponse(outcome.TransactionId, outcome.HoldId!.Value))
            : AccountTransactionCommand.FailureResult(outcome);
    }
}
