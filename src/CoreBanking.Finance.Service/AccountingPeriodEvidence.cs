using CoreBanking.Accounts.Contracts;
using CoreBanking.Finance.Service.Features;
using CoreBanking.Finance.Service.Persistence;
using Marten;

namespace CoreBanking.Finance.Service;

public static class AccountingPeriodEvidence
{
    public static async Task<PeriodReadinessResponse> ReadAsync(IQuerySession session, IDocumentStore store,
        Guid periodId, DateOnly start, DateOnly end, TimeProvider clock, CancellationToken token)
    {
        await using var capture = await FinanceJournalFence.TryCaptureAsync(store, session.TenantId, token);
        if (capture is null)
            return new(periodId, start, end, [], [], false, null, false, clock.GetUtcNow())
            { JournalsInFlight = true };

        return await ReadSnapshotAsync(capture.Session, store, periodId, start, end, clock,
            capture.EventWatermark, token);
    }

    private static async Task<PeriodReadinessResponse> ReadSnapshotAsync(IQuerySession session, IDocumentStore store,
        Guid periodId, DateOnly start, DateOnly end, TimeProvider clock, long watermark, CancellationToken token)
    {
        var schema = store.Options.Events.DatabaseSchemaName;
        var progress = (await session.QueryAsync<long>(
            $"select last_seq_id from {schema}.mt_event_progression where name = ?", token,
            nameof(TrialBalanceReadModel) + ":All")).Cast<long?>().SingleOrDefault();
        var balance = await session.LoadAsync<TrialBalanceReadModel>(TrialBalanceReadModel.ProjectionId, token);
        var journals = await session.Events.QueryAllRawEvents().Where(e => e.EventTypeName == "gl_journal_posted" && e.Sequence <= watermark)
            .ToListAsync(token);
        var target = FinanceEventWatermarks.LatestSequence<GLJournalPosted>(journals);
        var openings = journals.Select(e => (GLJournalPosted)e.Data)
            .Where(p => p.SourceFactType == nameof(AccountOpened) && p.BusinessDate <= end).ToArray();
        var daily = await session.Query<DailyAccrualCompletionReceipt>()
            .Where(r => r.BusinessDate >= start && r.BusinessDate <= end).ToListAsync(token);
        var capitalization = await session.Query<PeriodCapitalizationCompletionReceipt>()
            .Where(r => r.PeriodId == periodId && r.BusinessDate == end).ToListAsync(token);
        var missing = MissingDaily(openings, daily, start, end);
        var expectedCurrencies = openings.Select(o => o.Currency).Distinct(StringComparer.Ordinal).ToArray();
        if (expectedCurrencies.Length == 0) expectedCurrencies = ["USD", "CAD", "EUR"];
        var receivedCurrencies = capitalization.Select(r => r.Currency).ToHashSet(StringComparer.Ordinal);
        var period = await session.Events.AggregateStreamAsync<AccountingPeriod>(periodId, token: token);
        return new(periodId, start, end, missing,
            expectedCurrencies.Where(c => !receivedCurrencies.Contains(c)).Order(StringComparer.Ordinal).ToArray(),
            balance is not null && progress is not null && progress.Value >= target,
            balance is null ? null : balance.Balances.All(c => c.Value.Values.Sum() == 0),
            period is { IsClosed: true } && period.TenantId == session.TenantId &&
                period.PeriodStart == start && period.PeriodEnd == end, clock.GetUtcNow())
        { EventWatermark = watermark, TrialBalanceProjectionPosition = progress ?? 0, TrialBalanceTargetPosition = target };
    }

    public static MissingDailyAccrualCompletion[] MissingDaily(IEnumerable<GLJournalPosted> openings,
        IEnumerable<DailyAccrualCompletionReceipt> receipts, DateOnly start, DateOnly end)
    {
        var facts = openings.ToArray();
        var observed = receipts.Select(r => (r.BusinessDate, r.ProductId, r.ProductVersion, r.Currency)).ToHashSet();
        var missing = new List<MissingDailyAccrualCompletion>();
        for (var date = start; date <= end; date = date.AddDays(1))
        {
            var expected = facts.Where(o => o.BusinessDate <= date && o.ProductId is not null && o.ProductVersion is not null)
                .Select(o => (ProductId: o.ProductId!.Value, ProductVersion: o.ProductVersion!.Value, o.Currency)).Distinct().ToArray();
            if (expected.Length == 0) expected = [ (Guid.Empty, 0, "USD"), (Guid.Empty, 0, "CAD"), (Guid.Empty, 0, "EUR") ];
            missing.AddRange(expected.Where(e => !observed.Contains((date, e.ProductId, e.ProductVersion, e.Currency)))
                .OrderBy(e => e.ProductId).ThenBy(e => e.ProductVersion).ThenBy(e => e.Currency, StringComparer.Ordinal)
                .Select(e => new MissingDailyAccrualCompletion(date, e.ProductId, e.ProductVersion, e.Currency)));
        }
        return missing.ToArray();
    }
}
