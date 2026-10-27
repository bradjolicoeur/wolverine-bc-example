using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class GLJournalPosting
{
    public static IStartStream StartStream(GLJournalPosted posted)
    {
        GLJournalTransaction.ValidateForPosting(posted);
        return MartenOps.StartStream<GLJournalTransaction>(posted.SourceEventId, posted);
    }
}
