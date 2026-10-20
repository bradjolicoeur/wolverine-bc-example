using CoreBanking.Finance.Contracts;
using System.Text.Json;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Finance.Service.Messaging;

public sealed class FinanceJobEnvelopeMapper(
    IRabbitMqEnvelopeMapper native, BankTenantRegistry tenants, string brokerUserId) : IRabbitMqEnvelopeMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void MapEnvelopeToOutgoing(Envelope envelope, IBasicProperties outgoing)
    {
        native.MapEnvelopeToOutgoing(envelope, outgoing);
        outgoing.UserId = brokerUserId;
    }

    public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming)
    {
        native.MapIncomingToEnvelope(envelope, incoming);
        var includesBearerToken = envelope.Headers.Remove("service_token");
        envelope.Headers.Remove("authenticated_service_id");
        try
        {
            if (includesBearerToken || !string.Equals(incoming.UserId, brokerUserId, StringComparison.Ordinal) ||
                brokerUserId != "finance-service")
                throw new InvalidOperationException("Untrusted EOD broker publisher identity.");
            envelope.Headers["authenticated_service_id"] = incoming.UserId;
            var message = JsonSerializer.Deserialize<EndOfDayRunRequested>(envelope.Data!, Json)
                ?? throw new InvalidOperationException("Missing EOD service command.");
            EndOfDayRunHandler.ValidateContext(message, envelope, tenants, envelope.TenantId, envelope.TenantId);
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            envelope.Headers.Remove("service_token");
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedBankEnvelope>();
        }
    }
}
