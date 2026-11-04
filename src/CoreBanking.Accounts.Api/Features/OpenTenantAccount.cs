using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;
using Wolverine.Marten;

namespace CoreBanking.Accounts.Api.Features;

public record OpenTenantAccountRequest(decimal OpeningAmount = 0, string Currency = "USD", string? PartyId = null, Guid? ProductId = null, int? ProductVersion = null, DateOnly? AsOf = null);
public record OpenTenantAccountResponse(Guid Id, string? AccountReference = null);

public static class OpenTenantAccountEndpoint
{
    public static IResult Before(OpenTenantAccountRequest request) =>
        OpenAccountEndpoint.Before(new OpenAccountRequest(request.OpeningAmount, request.Currency, request.PartyId, request.ProductId, request.ProductVersion, request.AsOf));

    [WolverinePost("/api/tenants/{tenantId}/accounts")]
    [Authorize(Policy = BankAuthentication.Policies.Teller)]
    public static async Task<(IResult, IStartStream?)> Post(
        OpenTenantAccountRequest request, HttpContext http, IDocumentSession session, IMessageContext messages)
    {
        var outcome = await OpenAccountCommand.Execute(
            new OpenAccountRequest(request.OpeningAmount, request.Currency, request.PartyId, request.ProductId, request.ProductVersion, request.AsOf), http, session, messages, http.RequestAborted);
        if (outcome.IneligibleProduct) return (Results.BadRequest(new { error = "An eligible published product version matching the requested currency and business date is required." }), null);
        if (outcome.IneligibleParty) return (Results.BadRequest(new { error = "An eligible onboarded party is required to open an account." }), null);
        if (outcome.ReferenceExhausted) return (Results.Conflict(new { error = "Account display reference allocation is exhausted: each tenant can issue at most 9,999 unique references." }), null);
        if (outcome.InvalidKey) return (Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 printable ASCII characters." }), null);
        if (outcome.Conflict) return (Results.Conflict(new { error = "Idempotency-Key was already used for a different request." }), null);
        return (Results.Created($"/api/accounts/{outcome.AccountId}", new OpenTenantAccountResponse(outcome.AccountId, OpenAccountEndpoint.FormatReference(outcome.AccountReference))), outcome.Stream);
    }
}
