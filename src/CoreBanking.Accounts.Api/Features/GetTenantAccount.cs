using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public record GetTenantAccountResponse(Guid Id, decimal OpeningAmount, string Currency, string Status, AccountProductTerms? Terms = null, DateOnly? BusinessDate = null);

public static class GetTenantAccountEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/accounts/{id}")]
    [Authorize(Policy = BankAuthentication.Policies.AccountRead)]
    public static async Task<IResult> Get(Guid id, IQuerySession session, HttpContext http, CancellationToken cancellationToken)
    {
        var account = await session.Events.AggregateStreamAsync<DepositAccount>(id, token: cancellationToken);
        return account is null || !AccountReadAccess.OwnedWhenCustomer(http.User, account) ? Results.NotFound() : Results.Ok(
            new GetTenantAccountResponse(account.Id, account.OpeningAmount, account.Currency, account.Status, account.Terms, account.BusinessDate));
    }
}
