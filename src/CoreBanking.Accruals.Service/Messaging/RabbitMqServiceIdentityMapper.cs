using CoreBanking.Accruals.Service.Features;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Accruals.Service.Messaging;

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
        if (envelope.MessageType is "CoreBanking.Contracts.V1.PartyEligibleV1" or
            "CoreBanking.Contracts.V1.PartyIneligibleV1" or
            "CoreBanking.Contracts.V1.ProductVersionPublishedV1" or
            "CoreBanking.Contracts.V1.ProductRetiredV1" or
            "CoreBanking.Contracts.AccountOpened" or
            "CoreBanking.Contracts.V1.AccountTransactionPostedV1" or
            "CoreBanking.Contracts.V1.AccountLifecycleChangedV1" or
            "CoreBanking.Contracts.V1.AccountAccrualPostedV1")
        {
            envelope.Headers.Remove("service_token");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = "Integration events must use their authenticated subscription queue.";
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedAccountEvent>();
        }
    }
}
