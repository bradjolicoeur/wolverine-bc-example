using CoreBanking.Finance.Contracts.V1;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class IssueStatementHandler
{
    public static void Before(
        IssueStatementV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context) =>
        StatementIssuance.ValidateCommand(
            message.TenantId, message.CorrelationId, message.StatementId, envelope, tenants, context.TenantId);

    public static Task<IStartStream?> Handle(
        IssueStatementV1 message,
        Envelope envelope,
        IDocumentSession session,
        IDocumentStore store,
        BankTenantRegistry tenants,
        IMessageContext context,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        StatementIssuance.IssueAsync(message, envelope, session, store, tenants, context, timeProvider, cancellationToken);
}
