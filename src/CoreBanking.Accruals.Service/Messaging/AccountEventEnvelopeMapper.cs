using System.Text.Json;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Service.Features;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Accruals.Service.Messaging;

public sealed class AccountEventEnvelopeMapper(IRabbitMqEnvelopeMapper native, BankTenantRegistry tenants)
    : IRabbitMqEnvelopeMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void MapEnvelopeToOutgoing(Envelope envelope, IBasicProperties outgoing) =>
        native.MapEnvelopeToOutgoing(envelope, outgoing);

    public void MapIncomingToEnvelope(Envelope envelope, IReadOnlyBasicProperties incoming)
    {
        native.MapIncomingToEnvelope(envelope, incoming);
        envelope.Headers.Remove("authenticated_service_id");
        try
        {
            if (envelope.Headers.Remove("service_token") ||
                !string.Equals(incoming.UserId, "accounts-service", StringComparison.Ordinal))
                throw new InvalidOperationException("Untrusted Accounts broker publisher identity.");
            envelope.Headers["authenticated_service_id"] = incoming.UserId;
            if (envelope.MessageType == "CoreBanking.Contracts.AccountOpened")
            {
                var message = JsonSerializer.Deserialize<AccountOpened>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing account-opening payload.");
                AccountEventContext.Validate(message, envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.AccountTransactionPostedV1")
            {
                var message = JsonSerializer.Deserialize<AccountTransactionPostedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing account transaction payload.");
                AccountEventContext.Validate(message, envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.AccountLifecycleChangedV1")
            {
                var message = JsonSerializer.Deserialize<AccountLifecycleChangedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing account lifecycle payload.");
                AccountEventContext.Validate(message, envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.AccountAccrualPostedV1")
            {
                var message = JsonSerializer.Deserialize<AccountAccrualPostedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing account accrual payload.");
                AccountEventContext.Validate(message, envelope, tenants);
            }
            else
            {
                throw new InvalidOperationException("Unexpected Accounts integration event.");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedAccountEvent>();
        }
    }
}
