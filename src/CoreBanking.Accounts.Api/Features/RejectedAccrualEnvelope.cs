using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public sealed record RejectedAccrualEnvelope;
public sealed class RejectedAccrualCommandException(string reason) : InvalidOperationException(reason);

public static class RejectedAccrualEnvelopeHandler
{
    public static void Handle(RejectedAccrualEnvelope message, Envelope envelope) =>
        throw new RejectedAccrualCommandException("Rejected Accruals command before account session: " +
                                                  envelope.Headers["tenant-rejection-reason"]);
}
