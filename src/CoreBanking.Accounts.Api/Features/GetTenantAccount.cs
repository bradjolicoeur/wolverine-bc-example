using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Accounts.Api.Features;

public record GetTenantAccountResponse(Guid Id, decimal OpeningAmount, string Currency, string Status);

public static class GetTenantAccountEndpoint
{
    [WolverineGet("/api/tenants/{tenantId}/accounts/{id}")]
    [Authorize(Policy = "BankTenant")]
    public static async Task<IResult> Get(Guid id, IQuerySession session, CancellationToken cancellationToken)
    {
        var account = await session.Events.AggregateStreamAsync<DepositAccount>(id, token: cancellationToken);
        return account is null ? Results.NotFound() : Results.Ok(
            new GetTenantAccountResponse(account.Id, account.OpeningAmount, account.Currency, account.Status));
    }
}
