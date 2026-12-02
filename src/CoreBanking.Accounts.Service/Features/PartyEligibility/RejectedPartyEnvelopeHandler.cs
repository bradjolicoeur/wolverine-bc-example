using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public sealed record RejectedPartyEnvelope;
public sealed class RejectedPartyEnvelopeException(string reason) : InvalidOperationException(reason);

public static class RejectedPartyEnvelopeHandler
{
    public static void Handle(RejectedPartyEnvelope message, Envelope envelope) =>
        throw new RejectedPartyEnvelopeException("Rejected Party context before business session: " + envelope.Headers["tenant-rejection-reason"]);
}
