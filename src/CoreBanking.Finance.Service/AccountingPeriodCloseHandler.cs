using CoreBanking.Accruals.Contracts.V1;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Finance.Service.Persistence;
using CoreBanking.ServiceDefaults;
using JasperFx.Events;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class AccountingPeriodCloseHandler
{
    public static void Before(
        CloseAccountingPeriodV1 message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context) =>
        ValidateCommand(message, envelope, tenants, context.TenantId);

    public static async Task<IStartStream?> Handle(
        CloseAccountingPeriodV1 message,
        Envelope envelope,
        IDocumentSession session,
        IDocumentStore store,
        BankTenantRegistry tenants,
        IMessageContext context,
        ILogger<AccountingPeriod> logger,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ValidateCommand(message, envelope, tenants, context.TenantId);
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match period-close request.");

        var existing = await session.Events.AggregateStreamAsync<AccountingPeriod>(
            message.PeriodId, token: cancellationToken);
        if (existing is not null)
        {
            if (existing.IsClosed && existing.TenantId == message.TenantId &&
                existing.PeriodStart == message.PeriodStart && existing.PeriodEnd == message.PeriodEnd)
                return null;
            throw new InvalidOperationException("Accounting period identity was already used for a different period.");
        }

        var evidence = await AccountingPeriodEvidence.ReadAsync(session, store, message.PeriodId,
            message.PeriodStart, message.PeriodEnd, timeProvider, cancellationToken);
        if (evidence.JournalsInFlight)
            throw new InvalidOperationException("Accounting period cannot close while Finance journals are in flight; retry after they commit.");
        if (evidence.MissingDailyCompletions.Count != 0)
        {
            var missing = evidence.MissingDailyCompletions[0];
            throw new InvalidOperationException(missing.ProductId == Guid.Empty
                ? $"Accounting period cannot close until E5 reports empty-batch completion for every supported currency on {missing.BusinessDate:yyyy-MM-dd}."
                : $"Accounting period cannot close until E5 reports daily accrual completion for every opened product and currency on {missing.BusinessDate:yyyy-MM-dd}.");
        }
        if (evidence.MissingCapitalizationCurrencies.Count != 0)
            throw new InvalidOperationException("Accounting period cannot close until E5 reports month-end capitalization completion for every expected currency.");
        if (evidence.TrialBalanceFresh != true)
            throw new InvalidOperationException("Accounting period cannot close while the Finance trial balance projection is stale or absent.");
        if (evidence.TrialBalanceBalanced != true)
            throw new InvalidOperationException("Accounting period cannot close because the Finance trial balance is unbalanced or absent.");
        var watermark = evidence.EventWatermark;
        var trialBalanceWatermark = evidence.TrialBalanceProjectionPosition;

        var closedAt = timeProvider.GetUtcNow();
        var closed = new AccountingPeriodClosedEvent(
            message.TenantId, message.PeriodId, message.PeriodStart, message.PeriodEnd, closedAt,
            watermark, trialBalanceWatermark);
        var output = new AccountingPeriodClosedV1(
            message.TenantId, message.CorrelationId, message.PeriodId, message.PeriodStart, message.PeriodEnd, closedAt)
        {
            EventWatermark = watermark,
            TrialBalanceWatermark = trialBalanceWatermark
        };
        await context.PublishAsync(output, new DeliveryOptions { TenantId = message.TenantId });
        session.LastModifiedBy = envelope.Headers["actor_id"];
        session.CorrelationId = message.CorrelationId.ToString("D");
        session.CausationId = envelope.Id.ToString();
        logger.LogInformation(
            "Closed Finance accounting period {PeriodId} for tenant {TenantId} at event watermark {Watermark}",
            message.PeriodId, message.TenantId, watermark);
        return MartenOps.StartStream<AccountingPeriod>(message.PeriodId, closed);
    }

    public static void ValidateCommand(
        CloseAccountingPeriodV1 message, Envelope envelope, BankTenantRegistry tenants, string? contextTenant)
    {
        var headers = envelope.Headers;
        if (message.ContractVersion != 1 || message.PeriodId == Guid.Empty ||
            message.CorrelationId == Guid.Empty || message.PeriodStart == default ||
            message.PeriodEnd < message.PeriodStart ||
            message.PeriodEnd.DayNumber - message.PeriodStart.DayNumber >= 366 ||
            message.PeriodEnd.Day != DateTime.DaysInMonth(message.PeriodEnd.Year, message.PeriodEnd.Month) ||
            envelope.TenantId != message.TenantId || contextTenant != message.TenantId ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "finance-service" ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "human" ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(message.TenantId, issuer) ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Finance.Service" ||
            envelope.Source != publisher)
            throw new InvalidOperationException("Invalid or untrusted accounting period-close request.");
    }
}
