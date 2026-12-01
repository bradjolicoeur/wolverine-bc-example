using CoreBanking.Accounts.Contracts.V1;
using CoreBanking.Accruals.Service.Messaging;
using Marten;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public static class RecordAccountLifecycleHandler
{
    public static async Task Handle(
        AccountLifecycleChangedV1 message,
        Envelope envelope,
        IDocumentSession session,
        CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
        CancellationToken cancellationToken)
    {
        AccountEventContext.Validate(message, envelope, tenants);
        var sourceVersion = message.SourceStreamVersion
            ?? throw new InvalidOperationException("Accrual lifecycle source stream version is required.");
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Accrual lifecycle tenant does not match the session.");
        var account = await session.LoadAsync<AccrualAccountSnapshot>(message.AccountId, cancellationToken)
            ?? throw new InvalidOperationException("Accrual account opening input has not arrived.");
        if (account.TenantId != message.TenantId)
            throw new InvalidOperationException("Accrual lifecycle tenant does not match its account.");
        if (sourceVersion <= account.LifecycleStreamVersion) return;
        account.Status = message.Status;
        account.LifecycleStreamVersion = sourceVersion;
        session.Store(account);
    }
}
