using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Service.Messaging;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public static class RecordAccountTransactionHandler
{
    public static async Task Handle(
        AccountTransactionPostedV1 message,
        Envelope envelope,
        IDocumentSession session,
        CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
        CancellationToken cancellationToken)
    {
        AccountEventContext.Validate(message, envelope, tenants);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Accrual transaction tenant does not match the session.");
        var account = await session.LoadAsync<AccrualAccountSnapshot>(message.AccountId, cancellationToken)
            ?? throw new InvalidOperationException("Accrual account opening input has not arrived.");
        if (account.TenantId != message.TenantId || account.Currency != message.Currency ||
            account.Terms?.ProductId != message.ProductId || account.Terms.ProductVersion != message.ProductVersion)
            throw new InvalidOperationException("Account transaction conflicts with its immutable accrual terms.");
        if (account.HasSourceEvent(message.SourceEventId)) return;

        account.Transactions.Add(new AccrualAccountTransaction(
            message.SourceEventId,
            message.TransactionType,
            message.Amount,
            message.Currency,
            message.BusinessDate,
            message.SourceEventTimestamp,
            message.SourceStreamVersion));
        session.Store(account);
    }
}
