using Wolverine;

namespace CoreBanking.Finance.Service.Features;

// The raw integration payload remains on the quarantined envelope for inspection.
public sealed record RejectedBankEnvelope;
public sealed class RejectedBankTenantException(string reason) : InvalidOperationException(reason);

public static class RejectedBankEnvelopeHandler
{
    public static void Handle(RejectedBankEnvelope message, Envelope envelope) =>
        throw new RejectedBankTenantException(
            "Rejected tenant context before business session: " + envelope.Headers["tenant-rejection-reason"]);
}
