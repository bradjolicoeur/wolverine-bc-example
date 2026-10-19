using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;
using Wolverine.Marten;

namespace CoreBanking.Accounts.Api.Features;

public record OpenAccountRequest(decimal OpeningAmount = 0, string Currency = "USD");
public record OpenAccountResponse(Guid Id);

public static class OpenAccountEndpoint
{
    public static IResult Before(OpenAccountRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.OpeningAmount < 0 || decimal.Round(request.OpeningAmount, 2) != request.OpeningAmount)
            errors[nameof(request.OpeningAmount)] = ["Opening amount must be non-negative with at most two decimal places."];
        if (request.Currency is null || request.Currency.Length != 3 ||
            request.Currency.Any(character => character is < 'A' or > 'Z'))
            errors[nameof(request.Currency)] = ["Currency must be a three-letter uppercase code."];
        else if (request.Currency != "USD")
            errors[nameof(request.Currency)] = ["The synthetic walking skeleton supports USD only."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        return WolverineContinue.Result();
    }

    [WolverinePost("/api/accounts")]
    [Authorize(Policy = "Teller")]
    public static async Task<(IResult, IStartStream)> Post(
        OpenAccountRequest request, HttpContext http, IDocumentSession session, IMessageContext messages)
    {
        var id = Guid.NewGuid();
        var openedAt = DateTimeOffset.UtcNow;
        var actor = http.User.Identity!.Name!;
        var issuer = http.User.FindFirst("iss")!.Value;
        var subject = http.User.FindFirst("sub")!.Value;
        session.LastModifiedBy = actor;
        session.CorrelationId = messages.CorrelationId;
        session.CausationId = http.TraceIdentifier;
        session.SetHeader("actor", actor);
        session.SetHeader("actor_id", subject);
        session.SetHeader("actor_role", "teller");
        session.SetHeader("issuer", issuer);
        session.SetHeader("tenant_id", messages.TenantId!);
        session.SetHeader("publisher", "CoreBanking.Accounts.Api");

        await messages.PublishAsync(new Contracts.AccountOpened(
            id, messages.TenantId!, request.OpeningAmount, request.Currency, openedAt),
            new DeliveryOptions
            {
                TenantId = messages.TenantId,
                Headers =
                {
                    ["actor"] = actor,
                    ["actor_id"] = subject,
                    ["issuer"] = issuer,
                    ["tenant_id"] = messages.TenantId!,
                    ["actor_role"] = "teller",
                    ["publisher"] = "CoreBanking.Accounts.Api"
                }
            });

        return (Results.Created($"/api/accounts/{id}", new OpenAccountResponse(id)),
            MartenOps.StartStream<DepositAccount>(id,
                new AccountOpened(request.OpeningAmount, request.Currency, openedAt)));
    }
}
