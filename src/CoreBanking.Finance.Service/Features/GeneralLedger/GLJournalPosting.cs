using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class GLJournalPosting
{
    public static async Task<IStartStream> StartStreamAsync(
        GLJournalPosted posted, IDocumentSession session, CancellationToken token)
    {
        GLJournalTransaction.ValidateForPosting(posted);
        await FinanceJournalFence.AcquireWriterAsync(session, token);
        return MartenOps.StartStream<GLJournalTransaction>(posted.SourceEventId, posted);
    }
}
