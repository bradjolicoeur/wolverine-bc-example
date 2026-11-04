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
    [Authorize(Policy = BankAuthentication.Policies.FinanceRead)]
    public static async Task<IResult> Get(
        HttpContext http,
        BankTenantRegistry tenants,
        IDocumentStore store,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var tenantId = tenants.ResolveTenant(http.User);
        if (tenantId is null) return Results.Forbid();

        var projectionRows = await store.Advanced.AllProjectionProgress(tenantId, cancellationToken);
        var progress = projectionRows
            .Where(row => row.ShardName.StartsWith(nameof(TrialBalanceReadModel) + ":", StringComparison.Ordinal))
            .MaxBy(row => row.Sequence);
        // Progress is observed before the evidence snapshot, never after it: newer
        // daemon progress must not certify an older materialized balance.
        await using var capture = await FinanceJournalFence.TryCaptureAsync(store, tenantId, cancellationToken);
        var balance = capture is null ? null : await capture.Session.LoadAsync<TrialBalanceReadModel>(
            TrialBalanceReadModel.ProjectionId, cancellationToken);
        var events = capture is null ? [] : await capture.Session.Events.QueryAllRawEvents()
            .Where(e => e.EventTypeName == "gl_journal_posted" && e.Sequence <= capture.EventWatermark)
            .ToListAsync(cancellationToken);
        var projectionTarget = FinanceEventWatermarks.LatestSequence<GLJournalPosted>(events);
        var currentPosition = capture?.EventWatermark ?? 0;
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
            capture is not null && (projectionTarget == 0 || progress is not null && projectionPosition >= projectionTarget),
            progress?.LastUpdated,
            progressAge,
            balance?.LastProjectedAt,
            lines));
    }
}
