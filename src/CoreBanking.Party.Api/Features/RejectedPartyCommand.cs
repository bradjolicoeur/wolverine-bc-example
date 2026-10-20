using Wolverine;

namespace CoreBanking.Party.Api.Features;

public sealed record RejectedPartyCommand;
public sealed class RejectedPartyCommandException(string reason) : InvalidOperationException(reason);

public static class RejectedPartyCommandHandler
{
    public static void Handle(RejectedPartyCommand message, Envelope envelope) =>
        throw new RejectedPartyCommandException("Local onboarding commands cannot arrive over RabbitMQ.");
}
