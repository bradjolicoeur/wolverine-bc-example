using System.Text.Json;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Products.Contracts.V1;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Accounts.Api.Messaging;

public sealed class ProductCatalogEnvelopeMapper(IRabbitMqEnvelopeMapper native, BankTenantRegistry tenants) : IRabbitMqEnvelopeMapper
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
            if (bearer || incoming.UserId != "products-service") throw new InvalidOperationException("Untrusted broker publisher identity.");
            envelope.Headers["authenticated_service_id"] = incoming.UserId;
            if (envelope.MessageType == "CoreBanking.Contracts.V1.ProductVersionPublishedV1")
            {
                var m = JsonSerializer.Deserialize<ProductVersionPublishedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing product payload.");
                ProductCatalogContext.ValidateTerms(m);
                ProductCatalogContext.Validate(m.TenantId, m.ProductId, m.ContractVersion, m.CorrelationId, envelope, tenants, $"{m.ProductId:D}/{m.ProductVersion}");
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.ProductDisplayMetadataPublishedV1")
            {
                var m = JsonSerializer.Deserialize<ProductDisplayMetadataPublishedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing product display metadata payload.");
                ProductCatalogContext.ValidateDisplayMetadata(m);
                ProductCatalogContext.Validate(m.TenantId, m.ProductId, m.ContractVersion, m.CorrelationId,
                    envelope, tenants, $"{m.ProductId:D}/{m.ProductVersion}");
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.ProductRetiredV1")
            {
                var m = JsonSerializer.Deserialize<ProductRetiredV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing retirement payload.");
                if (m.RetiredAt == default) throw new InvalidOperationException("Missing retirement date.");
                ProductCatalogContext.Validate(m.TenantId, m.ProductId, m.ContractVersion, m.CorrelationId, envelope, tenants, m.ProductId.ToString("D"));
            }
            else throw new InvalidOperationException("Unexpected product contract.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedProductEnvelope>();
        }
    }
}
