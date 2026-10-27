using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class FeeAssessedHandler
{
    public static void Before(
        FeeAssessedV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context)
    {
        var fact = ToFact(message);
        AccrualFactJournalPosting.ValidateContext(fact, envelope, tenants);
        if (context.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance message context tenant does not match the fee fact.");
    }

    public static Task<IStartStream?> Handle(
        FeeAssessedV1 message,
        Envelope envelope,
        IDocumentSession session,
        BankTenantRegistry tenants,
        ILogger<GLJournalTransaction> logger,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        AccrualFactJournalPosting.PostAsync(ToFact(message), envelope, session, tenants, logger, timeProvider, cancellationToken);

    public static AccrualJournalFact ToFact(FeeAssessedV1 message)
    {
        if (message.ContractVersion != 1 || message.AccrualRunId == Guid.Empty ||
            string.IsNullOrWhiteSpace(message.RunKey) || message.CalculationVersion <= 0 ||
            string.IsNullOrWhiteSpace(message.DayCountConvention) ||
            message.DayCountConvention is not ("Actual365" or "Actual360") ||
            message.RoundingPolicy is not ("ToEven" or "AwayFromZero") ||
            message.BasisBalance < 0 || decimal.Round(message.BasisBalance, 2) != message.BasisBalance ||
            string.IsNullOrWhiteSpace(message.FeeCode) || message.FeeCode.Length > 64)
            throw new InvalidOperationException("Invalid assessed fee contract.");

        return new AccrualJournalFact(
            message.TenantId,
            message.CorrelationId,
            message.AccountId,
            message.ProductId,
            message.ProductVersion,
            message.SourceEventId,
            message.BusinessDate,
            message.Amount,
            message.Currency,
            nameof(FeeAssessedV1),
            message.SourceEventTimestamp,
            message.SourceStreamVersion,
            $"{message.RunKey}:fee:{message.FeeCode}:{message.AccountId:D}");
    }
}
