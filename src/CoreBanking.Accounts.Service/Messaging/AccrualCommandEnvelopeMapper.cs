using System.Text.Json;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.ServiceDefaults;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;

namespace CoreBanking.Accounts.Api.Messaging;

public sealed class AccrualCommandEnvelopeMapper(IRabbitMqEnvelopeMapper native, BankTenantRegistry tenants)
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
                !string.Equals(incoming.UserId, "accruals-service", StringComparison.Ordinal))
                throw new InvalidOperationException("Untrusted Accruals broker publisher identity.");
            envelope.Headers["authenticated_service_id"] = incoming.UserId;
            if (envelope.MessageType == "CoreBanking.Contracts.V1.PostAccountAccrualV1")
            {
                var command = JsonSerializer.Deserialize<PostAccountAccrualV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing account accrual command.");
                if (command.AccrualRunId == Guid.Empty)
                    throw new InvalidOperationException("Missing accrual batch identity.");
                AccountAccrualCommandContext.Validate(command.TenantId, command.CorrelationId, command.AccountId,
                    command.ProductId, command.ProductVersion, command.OperationKey, command.SourceEventId,
                    command.RunKey, command.BusinessDate, command.AccrualType, command.Amount, command.Currency,
                    command.BasisBalance, command.DayCountConvention, command.RoundingPolicy,
                    command.CalculationVersion, command.FeeCode, envelope, tenants);
            }
            else if (envelope.MessageType == "CoreBanking.Contracts.V1.CapitalizeInterestV1")
            {
                var command = JsonSerializer.Deserialize<CapitalizeInterestV1>(envelope.Data!, Json)
                    ?? throw new InvalidOperationException("Missing capitalization command.");
                if (command.CapitalizationBatchId == Guid.Empty)
                    throw new InvalidOperationException("Missing capitalization batch identity.");
                AccountAccrualCommandContext.Validate(command.TenantId, command.CorrelationId, command.AccountId,
                    command.ProductId, command.ProductVersion, command.OperationKey, command.SourceEventId,
                    command.RunKey, command.BusinessDate, "InterestCapitalized", command.Amount, command.Currency,
                    command.BasisBalance, command.DayCountConvention, command.RoundingPolicy,
                    command.CalculationVersion, null, envelope, tenants);
            }
            else
            {
                throw new InvalidOperationException("Unexpected Accruals command.");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            envelope.Headers.Remove("authenticated_service_id");
            envelope.Headers["rejected-tenant-id"] = envelope.TenantId;
            envelope.Headers["rejected-message-type"] = envelope.MessageType;
            envelope.Headers["tenant-rejection-reason"] = exception.Message;
            envelope.TenantId = null;
            envelope.SetMessageType<RejectedAccrualEnvelope>();
        }
    }
}
