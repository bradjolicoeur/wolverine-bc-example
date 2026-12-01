using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record RejectedProductCommand;
public sealed class RejectedProductCommandException(string reason) : InvalidOperationException(reason);

public static class RejectedProductCommandHandler
{
    public static void Handle(RejectedProductCommand message, Envelope envelope) =>
        throw new RejectedProductCommandException("Local product commands cannot arrive over RabbitMQ.");
}
