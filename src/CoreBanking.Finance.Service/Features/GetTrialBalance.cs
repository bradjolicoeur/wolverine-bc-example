using CoreBanking.Finance.Service.Persistence;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authorization;
using Wolverine.Http;

namespace CoreBanking.Finance.Service.Features;

public sealed record TrialBalanceLineResponse(string Currency, string Account, decimal Balance);

public sealed record GetTrialBalanceResponse(
    string TenantId,
    long ProjectionPosition,
    long EventStorePosition,
    long ProjectionTargetPosition,
    bool IsCurrent,
    DateTimeOffset? LastProjectionProgressUpdatedAt,
    double? ProjectionProgressUpdateAgeSeconds,
    DateTimeOffset? LastJournalProjectedAt,
    IReadOnlyList<TrialBalanceLineResponse> Lines);

public static class GetTrialBalanceEndpoint
{
    [WolverineGet("/api/finance/trial-balance")]
    [Authorize(Policy = BankAuthentication.Policies.Auditor)]
    public static async Task<IResult> Get(
        HttpContext http,
        BankTenantRegistry tenants,
        IDocumentStore store,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var tenantId = tenants.ResolveTenant(http.User);
        if (tenantId is null) return Results.Forbid();

        await using var session = store.QuerySession(tenantId);
        var balance = await session.LoadAsync<TrialBalanceReadModel>(
            TrialBalanceReadModel.ProjectionId, cancellationToken);
        var statistics = await store.Advanced.FetchEventStoreStatistics(tenantId, cancellationToken);
        var events = await session.Events.QueryAllRawEvents().ToListAsync(cancellationToken);
        var projectionTarget = FinanceEventWatermarks.LatestSequence<GLJournalPosted>(events);
        var projectionRows = await store.Advanced.AllProjectionProgress(tenantId, cancellationToken);
        var progress = projectionRows
            .Where(row => row.ShardName.StartsWith(nameof(TrialBalanceReadModel) + ":", StringComparison.Ordinal))
            .MaxBy(row => row.Sequence);
        // PostgreSQL's unused sequence starts at 1 even when there are no events to project.
        var currentPosition = statistics.EventCount == 0 ? 0 : statistics.EventSequenceNumber;
        var projectionPosition = progress?.Sequence ?? 0;
        double? progressAge = progress?.LastUpdated is { } updatedAt
            ? Math.Max(0, (timeProvider.GetUtcNow() - updatedAt).TotalSeconds)
            : null;
        var lines = balance?.Balances
            .OrderBy(currency => currency.Key, StringComparer.Ordinal)
            .SelectMany(currency => currency.Value
                .OrderBy(account => account.Key, StringComparer.Ordinal)
                .Select(account => new TrialBalanceLineResponse(currency.Key, account.Key, account.Value)))
            .ToArray() ?? [];

        return Results.Ok(new GetTrialBalanceResponse(
            tenantId,
            projectionPosition,
            currentPosition,
            projectionTarget,
            projectionPosition >= projectionTarget,
            progress?.LastUpdated,
            progressAge,
            balance?.LastProjectedAt,
            lines));
    }
}
