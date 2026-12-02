using System.Text.Json;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Party.Contracts.V1;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Accounts.Api.Messaging;

/// <summary>Authenticates the broker publisher and bank before the durable inbox selects a tenant database.</summary>
public sealed class PartyEligibilityEnvelopeMapper(IRabbitMqEnvelopeMapper native, BankTenantRegistry tenants)
    : IRabbitMqEnvelopeMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public void MapEnvelopeToOutgoing(Envelope envelope, IBasicProperties outgoing) => native.MapEnvelopeToOutgoing(envelope, outgoing);

    public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming)
    {
        native.MapIncomingToEnvelope(envelope, incoming);
        var bearer = envelope.Headers.Remove("service_token");
        envelope.Headers.Remove("authenticated_service_id");
        try
        {
            if (bearer || incoming.UserId != "party-service") throw new InvalidOperationException("Untrusted broker publisher identity.");
            envelope.Headers["authenticated_service_id"] = incoming.UserId;
            if (envelope.MessageType == "CoreBanking.Contracts.V1.PartyEligibleV1")
            {
                var message = JsonSerializer.Deserialize<PartyEligibleV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing eligibility payload.");
                PartyEligibilityContext.Validate(message.TenantId, message.PartyId, message.ContractVersion,
                    message.CorrelationId, message.EligibleAt, envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.PartyIneligibleV1")
            {
                var message = JsonSerializer.Deserialize<PartyIneligibleV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing ineligibility payload.");
                PartyEligibilityContext.Validate(message.TenantId, message.PartyId, message.ContractVersion,
                    message.CorrelationId, message.IneligibleAt, envelope, tenants);
            }
            else throw new InvalidOperationException("Unexpected Party contract.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedPartyEnvelope>();
        }
    }
}
