using System.Security.Claims;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public record GetAccountResponse(Guid Id, decimal OpeningAmount, string Currency, string Status, AccountProductTerms? Terms = null, DateOnly? BusinessDate = null);

public static class GetAccountEndpoint
{
    [WolverineGet("/api/accounts/{id}")]
    [Authorize(Policy = BankAuthentication.Policies.AccountRead)]
    public static async Task<IResult> Get(Guid id, IQuerySession session, HttpContext http, CancellationToken cancellationToken)
    {
        var account = await session.Events.AggregateStreamAsync<DepositAccount>(id, token: cancellationToken);
        return account is null || !AccountReadAccess.OwnedWhenCustomer(http.User, account) ? Results.NotFound() : Results.Ok(
            new GetAccountResponse(account.Id, account.OpeningAmount, account.Currency, account.Status, account.Terms, account.BusinessDate));
    }
}

public static class AccountReadAccess
{
    public static bool OwnedWhenCustomer(ClaimsPrincipal user, DepositAccount account) =>
        OwnedWhenCustomer(user, account.PartyId);

    public static bool OwnedWhenCustomer(ClaimsPrincipal user, string? partyId) =>
        !user.IsInRole("customer") ||
        (user.FindFirst("party_id")?.Value is { Length: > 0 } ownerPartyId &&
         string.Equals(partyId, ownerPartyId, StringComparison.Ordinal));
}
