using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public sealed record RejectedAccountEvent;
public sealed class RejectedAccountEventException(string reason) : InvalidOperationException(reason);

public static class RejectedAccountEventHandler
{
    public static void Handle(RejectedAccountEvent message, Envelope envelope) =>
        throw new RejectedAccountEventException("Rejected Accounts context before business session: " +
                                                envelope.Headers["tenant-rejection-reason"]);
}
