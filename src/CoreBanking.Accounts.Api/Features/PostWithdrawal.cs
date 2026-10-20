using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record PostWithdrawalRequest(decimal Amount, string? Currency, DateOnly BusinessDate);
public sealed record PostWithdrawalResponse(Guid TransactionId);

public static class PostWithdrawalEndpoint
{
    public static IResult Before(PostWithdrawalRequest request) =>
        AccountTransactionValidation.Validate(request.Amount, request.Currency, request.BusinessDate)
        ?? WolverineContinue.Result();

    [WolverinePost("/api/accounts/{accountId}/withdrawals")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<IResult> Post(
        Guid accountId,
        PostWithdrawalRequest request,
        HttpContext http,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken)
    {
        var outcome = await AccountTransactionCommand.Execute(
            accountId,
            AccountTransactionOperation.Withdrawal,
            request.Amount,
            request.Currency!,
            request.BusinessDate,
            null,
            http,
            session,
            messages,
            cancellationToken);
        return outcome.Failure == AccountTransactionFailure.None
            ? Results.Ok(new PostWithdrawalResponse(outcome.TransactionId))
            : AccountTransactionCommand.FailureResult(outcome);
    }
}
