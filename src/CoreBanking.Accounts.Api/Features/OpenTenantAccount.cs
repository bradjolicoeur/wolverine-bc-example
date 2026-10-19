using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;
using Wolverine.Marten;

namespace CoreBanking.Accounts.Api.Features;

public record OpenTenantAccountRequest(decimal OpeningAmount = 0, string Currency = "USD");
public record OpenTenantAccountResponse(Guid Id);

public static class OpenTenantAccountEndpoint
{
    public static IResult Before(OpenTenantAccountRequest request) =>
        OpenAccountEndpoint.Before(new OpenAccountRequest(request.OpeningAmount, request.Currency));

    [WolverinePost("/api/tenants/{tenantId}/accounts")]
    [Authorize(Policy = "Teller")]
    public static async Task<(IResult, IStartStream)> Post(
        OpenTenantAccountRequest request, HttpContext http, IDocumentSession session, IMessageContext messages)
    {
        var (_, stream) = await OpenAccountEndpoint.Post(
            new OpenAccountRequest(request.OpeningAmount, request.Currency), http, session, messages);
        return (Results.Created($"/api/accounts/{stream.StreamId}", new OpenTenantAccountResponse(stream.StreamId)), stream);
    }
}
