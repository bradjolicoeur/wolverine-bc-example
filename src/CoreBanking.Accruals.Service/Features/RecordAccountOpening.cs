using CoreBanking.Accounts.Contracts;
using CoreBanking.Accruals.Service.Messaging;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public static class RecordAccountOpeningHandler
{
    public static async Task Handle(
        AccountOpened message,
        Envelope envelope,
        IDocumentSession session,
        CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
        CancellationToken cancellationToken)
    {
        AccountEventContext.Validate(message, envelope, tenants);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Accrual account input tenant does not match the session.");

        var existing = await session.LoadAsync<AccrualAccountSnapshot>(message.AccountId, cancellationToken);
        if (existing is not null)
        {
            if (existing.TenantId != message.TenantId || existing.OpeningBalance != message.OpeningAmount ||
                existing.Currency != message.Currency || existing.Terms != message.Terms)
                throw new InvalidOperationException("Account opening replay conflicts with the immutable accrual input.");
            return;
        }

        session.Store(new AccrualAccountSnapshot
        {
            Id = message.AccountId,
            TenantId = message.TenantId,
            OpeningBalance = message.OpeningAmount,
            OpeningBusinessDate = message.BusinessDate!.Value,
            OpenedAt = message.OpenedAt,
            OpeningStreamVersion = 1,
            Currency = message.Currency,
            Terms = message.Terms,
            Status = "Open",
            LifecycleStreamVersion = 1
        });
    }
}
