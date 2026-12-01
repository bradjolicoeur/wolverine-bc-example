using CoreBanking.Accounts.Contracts.V1;
using Marten;
using Wolverine;

namespace CoreBanking.Accounts.Api.Features;

public static class CapitalizeAccountInterestHandler
{
    public static Task Handle(
        CapitalizeInterestV1 command,
        Envelope envelope,
        IDocumentSession session,
        IMessageContext messages,
        CancellationToken cancellationToken) =>
        AccountAccrualPosting.Apply(
            command.TenantId, command.CorrelationId, command.CapitalizationBatchId,
            command.AccountId, command.ProductId,
            command.ProductVersion, command.OperationKey, command.SourceEventId, command.RunKey,
            command.BusinessDate, "InterestCapitalized", command.Amount, command.Currency,
            command.BasisBalance, command.DayCountConvention, command.RoundingPolicy, null,
            command.CalculationVersion, command.SourceEventTimestamp, command.SourceStreamVersion,
            envelope, session, messages, cancellationToken);
}
