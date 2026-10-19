using System.Text.Json;
using CoreBanking.Contracts;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Finance.Service.Messaging;

/// <summary>Reject invalid bank context before the durable inbox selects a tenant database.</summary>
public sealed class BankTenantEnvelopeMapper(IRabbitMqEnvelopeMapper native, BankTenantRegistry tenants)
    : IRabbitMqEnvelopeMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void MapEnvelopeToOutgoing(Envelope envelope, IBasicProperties outgoing) =>
        native.MapEnvelopeToOutgoing(envelope, outgoing);

    public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming)
    {
        native.MapIncomingToEnvelope(envelope, incoming);
        try
        {
            var message = JsonSerializer.Deserialize<AccountOpened>(envelope.Data!, Json)
                ?? throw new InvalidOperationException("Missing account-opening tenant contract.");
            AccountOpenedHandler.ValidateContext(message, envelope, tenants);
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            // No tenant DB exists for unknown ids. Quarantine only in the service master store,
            // preserving the original id, payload and claimed tenant for inspection, never fallback business writes.
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedBankEnvelope>();
        }
    }
}
