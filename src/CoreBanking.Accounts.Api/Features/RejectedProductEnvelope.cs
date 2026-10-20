using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public sealed record RejectedProductEnvelope;
public sealed class RejectedProductEnvelopeException(string reason) : InvalidOperationException(reason);

public static class RejectedProductEnvelopeHandler
{
    public static void Handle(RejectedProductEnvelope message, Envelope envelope) =>
        throw new RejectedProductEnvelopeException("Rejected Product context before business session: " + envelope.Headers["tenant-rejection-reason"]);
}
