using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Finance.Service;

public static class PeriodCapitalizationCompletedHandler
{
    public static void Before(
        PeriodCapitalizationCompletedV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context) =>
        AccrualCompletionValidation.ValidateContext(message, envelope, tenants, context);

    public static async Task Handle(
        PeriodCapitalizationCompletedV1 message,
        Envelope envelope,
        IDocumentSession session,
        BankTenantRegistry tenants,
        IMessageContext context,
        CancellationToken cancellationToken)
    {
        AccrualCompletionValidation.ValidateContext(message, envelope, tenants, context);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match capitalization completion.");

        var receipt = PeriodCapitalizationCompletionReceipt.From(message);
        var existing = await session.LoadAsync<PeriodCapitalizationCompletionReceipt>(receipt.Id, cancellationToken);
        if (existing is not null)
        {
            if (!existing.Matches(receipt))
                throw new InvalidOperationException("Capitalization completion identity was reused with different facts.");
            return;
        }

        session.LastModifiedBy = "accruals-service";
        session.CorrelationId = message.CorrelationId.ToString("D");
        session.CausationId = message.PeriodId.ToString("D");
        session.Store(receipt);
    }
}
