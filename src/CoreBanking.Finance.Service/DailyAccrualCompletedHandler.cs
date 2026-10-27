using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Finance.Service;

public static class DailyAccrualCompletedHandler
{
    public static void Before(
        DailyAccrualCompletedV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context) =>
        AccrualCompletionValidation.ValidateContext(message, envelope, tenants, context);

    public static async Task Handle(
        DailyAccrualCompletedV1 message,
        Envelope envelope,
        IDocumentSession session,
        BankTenantRegistry tenants,
        IMessageContext context,
        CancellationToken cancellationToken)
    {
        AccrualCompletionValidation.ValidateContext(message, envelope, tenants, context);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match daily accrual completion.");

        var receipt = DailyAccrualCompletionReceipt.From(message);
        var existing = await session.LoadAsync<DailyAccrualCompletionReceipt>(receipt.Id, cancellationToken);
        if (existing is not null)
        {
            if (!existing.Matches(receipt))
                throw new InvalidOperationException("Daily accrual completion identity was reused with different facts.");
            return;
        }

        session.LastModifiedBy = "accruals-service";
        session.CorrelationId = message.CorrelationId.ToString("D");
        session.CausationId = message.AccrualRunId.ToString("D");
        session.Store(receipt);
    }
}
