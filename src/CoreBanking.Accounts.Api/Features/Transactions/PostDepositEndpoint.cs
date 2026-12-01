using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record PostDepositRequest(decimal Amount, string? Currency, DateOnly BusinessDate);
public sealed record PostDepositResponse(Guid TransactionId);

public static class PostDepositEndpoint
{
    public static IResult Before(PostDepositRequest request) =>
        AccountTransactionValidation.Validate(request.Amount, request.Currency, request.BusinessDate)
        ?? WolverineContinue.Result();

    [WolverinePost("/api/accounts/{accountId}/deposits")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<IResult> Post(
        Guid accountId,
        PostDepositRequest request,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var outcome = await AccountTransactionCommand.Execute(
            accountId,
            AccountTransactionOperation.Deposit,
            request.Amount,
            request.Currency!,
            request.BusinessDate,
            null,
            http,
            session,
            messages,
            cancellationToken);
        return outcome.Failure == AccountTransactionFailure.None
            ? Results.Ok(new PostDepositResponse(outcome.TransactionId))
            : AccountTransactionCommand.FailureResult(outcome);
    }
}
