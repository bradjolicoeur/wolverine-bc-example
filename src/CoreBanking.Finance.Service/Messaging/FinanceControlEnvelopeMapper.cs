using System.Text.Json;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Finance.Service.Messaging;

public sealed class FinanceControlEnvelopeMapper(
    IRabbitMqEnvelopeMapper native,
    BankTenantRegistry tenants,
    string brokerUserId = "finance-service") : IRabbitMqEnvelopeMapper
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
        envelope.Headers.Remove("authenticated_service_id");
        try
        {
            if (envelope.Headers.Remove("service_token") ||
                !string.Equals(incoming.UserId, "finance-service", StringComparison.Ordinal))
                throw new InvalidOperationException("Untrusted Finance control-message broker identity.");
            envelope.Headers["authenticated_service_id"] = incoming.UserId;

            string? tenantId = null;
            switch (envelope.MessageType)
            {
                case "CoreBanking.Contracts.V1.CloseAccountingPeriodV1":
                    tenantId = JsonSerializer.Deserialize<CloseAccountingPeriodV1>(envelope.Data!, Json)?.TenantId;
                    break;
                case "CoreBanking.Contracts.V1.IssueStatementV1":
                    tenantId = JsonSerializer.Deserialize<IssueStatementV1>(envelope.Data!, Json)?.TenantId;
                    break;
                case "CoreBanking.Contracts.V1.ReissueStatementV1":
                    tenantId = JsonSerializer.Deserialize<ReissueStatementV1>(envelope.Data!, Json)?.TenantId;
                    break;
                default:
                    throw new InvalidOperationException("Unexpected Finance control message.");
            }

            if (string.IsNullOrWhiteSpace(tenantId) || envelope.TenantId != tenantId ||
                !envelope.Headers.TryGetValue("tenant_id", out var headerTenant) || headerTenant != tenantId ||
                !envelope.Headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenantId, issuer) ||
                !envelope.Headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Finance.Service" ||
                envelope.Source != publisher)
                throw new InvalidOperationException("Untrusted Finance control-message tenant or publisher context.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<Features.RejectedBankEnvelope>();
        }
    }
}
