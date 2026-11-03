using System.Text.Json;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Finance.Service.Messaging;

/// <summary>Reject invalid bank context before the durable inbox selects a tenant database.</summary>
public sealed class BankTenantEnvelopeMapper(
    IRabbitMqEnvelopeMapper native,
    BankTenantRegistry tenants,
    string brokerUserId = "finance-service",
    string expectedPublisherUserId = "accounts-service",
    bool accountTransactionPosted = false) : IRabbitMqEnvelopeMapper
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
        string[]? validationFailures = null;
        try
        {
            if (includesBearerToken || !string.Equals(incoming.UserId, expectedPublisherUserId, StringComparison.Ordinal))
                throw new InvalidOperationException("Untrusted broker publisher identity.");
            envelope.Headers["authenticated_service_id"] = incoming.UserId;
            if (accountTransactionPosted)
            {
                var message = JsonSerializer.Deserialize<AccountTransactionPostedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing account transaction tenant contract.");
                validationFailures = AccountTransactionPostedHandler.ContextValidationFailures(message, envelope, tenants);
                if (validationFailures.Length > 0)
                    throw new InvalidOperationException("Untrusted account transaction tenant, publisher, actor, or contract context.");
            }
            else
            {
                var message = JsonSerializer.Deserialize<AccountOpened>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing account-opening tenant contract.");
                validationFailures = AccountOpenedHandler.ContextValidationFailures(message, envelope, tenants);
                if (validationFailures.Length > 0)
                    throw new InvalidOperationException("Untrusted account-opening tenant, publisher or actor context.");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            // Quarantine only in the service master store; never persist a credential or use a fallback business tenant.
            envelope.Headers.Remove("service_token");
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = validationFailures is { Length: > 0 }
                ? $"Validation checks failed: {string.Join(", ", validationFailures)}. {exception.Message}"
                : exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedBankEnvelope>();
        }
    }
}
