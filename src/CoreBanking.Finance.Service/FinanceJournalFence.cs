using System.Data;
using Marten;

namespace CoreBanking.Finance.Service;

public static class FinanceJournalFence
{
    // Advisory locks are database-local. Finance uses a separate database per tenant.
    internal const long LockId = 0x46494E414E4345;

    public static async Task AcquireWriterAsync(IDocumentSession session, CancellationToken token)
    {
        await session.BeginTransactionAsync(token);
        await session.QueryAsync<bool>("select true from pg_advisory_xact_lock_shared(?)", token, LockId);
    }

    public static async Task<bool> TryAcquireCaptureAsync(IDocumentSession session, CancellationToken token)
    {
        await session.BeginTransactionAsync(token);
        return (await session.QueryAsync<bool>("select pg_try_advisory_xact_lock(?)", token, LockId)).Single();
    }

    public static async Task<FinanceJournalSnapshot?> TryCaptureAsync(
        IDocumentStore store, string tenantId, CancellationToken token)
    {
        await using var fence = store.LightweightSession(tenantId);
        if (!await TryAcquireCaptureAsync(fence, token)) return null;

        var snapshot = store.LightweightSession(new Marten.Services.SessionOptions
        {
            TenantId = tenantId,
            IsolationLevel = IsolationLevel.RepeatableRead
        });
        try
        {
            // Start the evidence snapshot only AFTER exclusive acquisition, on another
            // connection: the acquisition query itself could see an uncommitted writer.
            await snapshot.BeginTransactionAsync(token);
            var schema = store.Options.Events.DatabaseSchemaName;
            var watermark = (await snapshot.QueryAsync<long>(
                $"select coalesce(max(seq_id), 0) from {schema}.mt_events", token)).Single();
            // Release exclusive capture on return; keep the evidence snapshot, not the
            // lock, through artifact construction. Subsequent journals get higher IDs.
            return new FinanceJournalSnapshot(snapshot, watermark);
        }
        catch
        {
            await snapshot.DisposeAsync();
            throw;
        }
    }
}

public sealed record FinanceJournalSnapshot(IDocumentSession Session, long EventWatermark) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Session.DisposeAsync();
}
