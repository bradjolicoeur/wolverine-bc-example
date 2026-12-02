using CoreBanking.Accounts.Api.Features;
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

    public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming)
    {
        native.MapIncomingToEnvelope(envelope, incoming);
        // Only dedicated integration listeners may assign this trusted marker.
        envelope.Headers.Remove("authenticated_service_id");
        if (envelope.MessageType is "CoreBanking.Contracts.V1.PostAccountAccrualV1" or
            "CoreBanking.Contracts.V1.CapitalizeInterestV1" or
            "CoreBanking.Contracts.V1.AccountLifecycleChangedV1" or
            "CoreBanking.Contracts.V1.AccountAccrualPostedV1")
        {
            envelope.Headers.Remove("service_token");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = "Accrual integration messages must use their authenticated subscription queue.";
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedAccrualEnvelope>();
            return;
        }
        if (envelope.MessageType is "CoreBanking.Contracts.V1.PartyEligibleV1" or "CoreBanking.Contracts.V1.PartyIneligibleV1" or "CoreBanking.Contracts.V1.ProductVersionPublishedV1" or "CoreBanking.Contracts.V1.ProductRetiredV1")
        {
            envelope.Headers.Remove("service_token");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = "Integration events must use their authenticated subscription queue.";
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedPartyEnvelope>();
        }
    }
}
