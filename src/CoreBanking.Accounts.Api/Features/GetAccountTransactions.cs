using System.Security.Claims;
using CoreBanking.Accounts.Api.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public sealed record GetAccountTransactionsResponse(
    Guid AccountId,
    IReadOnlyList<AccountTransactionReadModel> Transactions,
    long StreamVersion,
    long ProjectionPosition);

public static class GetAccountTransactionsEndpoint
{
    [WolverineGet("/api/accounts/{accountId}/transactions")]
    [Authorize(Policy = BankAuthentication.Policies.AccountRead)]
    public static async Task<IResult> Get(
        Guid accountId,
        IQuerySession session,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var balance = await session.LoadAsync<AccountBalanceReadModel>(accountId, cancellationToken);
        if (balance is null || !AccountReadAccess.OwnedWhenCustomer(user, balance.PartyId))
            return Results.NotFound();
        return Results.Ok(new GetAccountTransactionsResponse(
            balance.Id,
            balance.Transactions,
            balance.StreamVersion,
            balance.ProjectionPosition));
    }
}
