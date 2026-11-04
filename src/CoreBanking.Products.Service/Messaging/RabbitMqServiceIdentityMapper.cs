using CoreBanking.Products.Service.Features;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Products.Service.Messaging;

public sealed class RabbitMqServiceIdentityMapper(IRabbitMqEnvelopeMapper native, string brokerUserId)
    : IRabbitMqEnvelopeMapper
{
    public void MapEnvelopeToOutgoing(Envelope envelope, IBasicProperties outgoing)
    {
        native.MapEnvelopeToOutgoing(envelope, outgoing);
        outgoing.UserId = brokerUserId;
    }

    public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming)
    {
        native.MapIncomingToEnvelope(envelope, incoming);
        if (envelope.MessageType is "CoreBanking.Products.Service.Features.DraftProduct" or "CoreBanking.Products.Service.Features.DefineProductTerms" or "CoreBanking.Products.Service.Features.PublishProductVersion" or "CoreBanking.Products.Service.Features.RetireProduct" or "CoreBanking.Products.Service.Features.AssignProductDisplayMetadata" or "CoreBanking.Products.Service.Features.RepublishProductDisplayMetadata" or "CoreBanking.Contracts.V1.PublishProductVersionV1")
        {
            envelope.Headers.Remove("service_token");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedProductCommand>();
        }
    }
}
