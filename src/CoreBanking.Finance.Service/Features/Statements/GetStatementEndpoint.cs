using CoreBanking.Finance.Service.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public sealed record GetStatementResponse(
    string TenantId,
    Guid StatementId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    string Currency,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    int CurrentRevision,
    long StatementProjectionPosition,
    long StatementProjectionWatermark,
    long EventStorePosition,
    long ProjectionTargetPosition,
    bool IsFresh,
    DateTimeOffset? LastProjectionProgressUpdatedAt,
    double? ProjectionProgressUpdateAgeSeconds,
    DateTimeOffset? LastStatementProjectedAt,
    IReadOnlyList<StatementRevisionIssuedEvent> Revisions)
{
    public StatementBalanceSnapshot? Balances { get; init; }
    public string BalanceStatus => Balances is null ? "Unavailable" : "Available";
}

public static class GetStatementEndpoint
{
    [WolverineGet("/api/finance/accounts/{accountId:guid}/statements/{statementId:guid}")]
    [Authorize(Policy = BankAuthentication.Policies.FinanceRead)]
    public static async Task<IResult> Get(
        Guid accountId,
        Guid statementId,
        HttpContext http,
        BankTenantRegistry tenants,
        IDocumentStore store,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var tenantId = tenants.ResolveTenant(http.User);
        if (tenantId is null) return Results.Forbid();
        await using var session = store.QuerySession(tenantId);
        var progress = (await store.Advanced.AllProjectionProgress(tenantId, cancellationToken))
            .SingleOrDefault(row => row.ShardName == nameof(StatementReadModel) + ":All");
        var statement = await session.LoadAsync<StatementReadModel>(statementId, cancellationToken);
        if (statement is null || statement.TenantId != tenantId || statement.AccountId != accountId)
            return Results.NotFound();

        var statistics = await store.Advanced.FetchEventStoreStatistics(tenantId, cancellationToken);
        var events = await session.Events.QueryAllRawEvents().ToListAsync(cancellationToken);
        var projectionTarget = FinanceEventWatermarks.LatestSequence<StatementRevisionIssuedEvent>(events);
        double? age = progress?.LastUpdated is { } updatedAt
            ? Math.Max(0, (timeProvider.GetUtcNow() - updatedAt).TotalSeconds)
            : null;

        return Results.Ok(new GetStatementResponse(
            tenantId, statementId, statement.AccountId, statement.ProductId, statement.ProductVersion,
            statement.Currency, statement.PeriodStart, statement.PeriodEnd, statement.CurrentRevision,
            statement.ProjectionPosition, progress?.Sequence ?? 0, statistics.EventSequenceNumber,
            projectionTarget, projectionTarget == 0 || progress is not null && progress.Sequence >= projectionTarget, progress?.LastUpdated, age,
            statement.LastProjectedAt, statement.Revisions) { Balances = statement.Balances });
    }
}
