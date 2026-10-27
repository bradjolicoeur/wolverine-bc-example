using System.Text.Json;
using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Finance.Service.Messaging;

public sealed class AccrualFactEnvelopeMapper(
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
                !string.Equals(incoming.UserId, "accruals-service", StringComparison.Ordinal))
                throw new InvalidOperationException("Untrusted accruals broker publisher identity.");

            envelope.Headers["authenticated_service_id"] = incoming.UserId;
            if (envelope.MessageType == "CoreBanking.Contracts.V1.InterestAccruedV1")
            {
                var message = JsonSerializer.Deserialize<InterestAccruedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing interest accrual payload.");
                AccrualFactJournalPosting.ValidateContext(InterestAccruedHandler.ToFact(message), envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.FeeAssessedV1")
            {
                var message = JsonSerializer.Deserialize<FeeAssessedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing fee assessment payload.");
                AccrualFactJournalPosting.ValidateContext(FeeAssessedHandler.ToFact(message), envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.DailyAccrualCompletedV1")
            {
                var message = JsonSerializer.Deserialize<DailyAccrualCompletedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing daily accrual completion payload.");
                AccrualCompletionValidation.Validate(message, envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.PeriodCapitalizationCompletedV1")
            {
                var message = JsonSerializer.Deserialize<PeriodCapitalizationCompletedV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing period capitalization completion payload.");
                AccrualCompletionValidation.Validate(message, envelope, tenants);
            }
            else
            {
                throw new InvalidOperationException("Unexpected accrual integration fact.");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedBankEnvelope>();
        }
    }
}
