using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Accounts.Api.Messaging;

public sealed class RabbitMqServiceIdentityMapper(IRabbitMqEnvelopeMapper native, string brokerUserId)
    : IRabbitMqEnvelopeMapper
{
    public void MapEnvelopeToOutgoing(Envelope envelope, IBasicProperties outgoing)
    {
        native.MapEnvelopeToOutgoing(envelope, outgoing);
        outgoing.UserId = brokerUserId;
    }

    public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming) =>
        native.MapIncomingToEnvelope(envelope, incoming);
}
