using CoreBanking.ServiceDefaults;
using Marten;

namespace CoreBanking.Finance.Service.Features;

public record GetJournalDiagnosticsResponse(
    Guid Id, Guid AccountId, string Currency, GLJournalLine[] Lines, DateTimeOffset PostedAt);

public static class GetJournalDiagnosticsEndpoint
{
    public static IEndpointConventionBuilder MapGetJournalDiagnosticsEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/diagnostics/tenants/{tenantId}/journals/{id:guid}", Get)
            .RequireAuthorization(BankAuthentication.Policies.Operations);

    public static async Task<IResult> Get(
        string tenantId, Guid id, IDocumentStore store, BankTenantRegistry tenants, CancellationToken cancellationToken)
    {
        if (tenants.FindByTenant(tenantId) is null) return Results.NotFound();
        await using var session = store.QuerySession(tenantId);
        var journal = await session.Events.AggregateStreamAsync<GLJournalTransaction>(id, token: cancellationToken);
        return journal is null ? Results.NotFound() : Results.Ok(
            new GetJournalDiagnosticsResponse(journal.Id, journal.AccountId, journal.Currency, journal.Lines, journal.PostedAt));
    }
}
