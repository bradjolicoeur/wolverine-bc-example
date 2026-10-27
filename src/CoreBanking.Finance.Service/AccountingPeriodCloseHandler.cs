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

        var events = await session.Events.QueryAllRawEvents().ToListAsync(cancellationToken);
        var latestJournalPosition = FinanceEventWatermarks.LatestSequence<GLJournalPosted>(events);
        var dailyReceipts = await session.Query<DailyAccrualCompletionReceipt>()
            .Where(receipt => receipt.BusinessDate >= message.PeriodStart &&
                              receipt.BusinessDate <= message.PeriodEnd)
            .ToListAsync(cancellationToken);
        var openingFacts = events
            .Select(@event => @event.Data)
            .OfType<GLJournalPosted>()
            .Where(posted => posted.SourceFactType == nameof(AccountOpened) &&
                             posted.BusinessDate <= message.PeriodEnd)
            .ToList();
        for (var date = message.PeriodStart; date <= message.PeriodEnd; date = date.AddDays(1))
        {
            var expectedProducts = openingFacts
                .Where(opening => opening.BusinessDate <= date && opening.ProductId is not null &&
                                  opening.ProductVersion is not null)
                .Select(opening => (ProductId: opening.ProductId!.Value, ProductVersion: opening.ProductVersion!.Value,
                    opening.Currency))
                .ToHashSet();
            var completions = dailyReceipts.Where(receipt => receipt.BusinessDate == date).ToArray();
            if (expectedProducts.Count == 0)
            {
                var emptyCurrencies = completions
                    .Where(receipt => receipt.ProductId == Guid.Empty && receipt.ProductVersion == 0)
                    .Select(receipt => receipt.Currency)
                    .ToHashSet(StringComparer.Ordinal);
                if (!new[] { "USD", "CAD", "EUR" }.All(emptyCurrencies.Contains))
                    throw new InvalidOperationException(
                        $"Accounting period cannot close until E5 reports empty-batch completion for every supported currency on {date:yyyy-MM-dd}.");
            }
            else
            {
                var completedProducts = completions
                    .Where(receipt => receipt.ProductId != Guid.Empty && receipt.ProductVersion > 0)
                    .Select(receipt => (receipt.ProductId, receipt.ProductVersion, receipt.Currency))
                    .ToHashSet();
                if (!expectedProducts.IsSubsetOf(completedProducts))
                    throw new InvalidOperationException(
                        $"Accounting period cannot close until E5 reports daily accrual completion for every opened product and currency on {date:yyyy-MM-dd}.");
            }
        }

        var expectedCapitalizationCurrencies = openingFacts
            .Select(opening => opening.Currency)
            .ToHashSet(StringComparer.Ordinal);
        if (expectedCapitalizationCurrencies.Count == 0)
            expectedCapitalizationCurrencies.UnionWith(["USD", "CAD", "EUR"]);
        var capitalizationReceipts = await session.Query<PeriodCapitalizationCompletionReceipt>()
            .Where(receipt => receipt.PeriodId == message.PeriodId &&
                              receipt.BusinessDate == message.PeriodEnd)
            .ToListAsync(cancellationToken);
        var capitalizedCurrencies = capitalizationReceipts
            .Select(receipt => receipt.Currency)
            .ToHashSet(StringComparer.Ordinal);
        if (!expectedCapitalizationCurrencies.IsSubsetOf(capitalizedCurrencies))
            throw new InvalidOperationException(
                "Accounting period cannot close until E5 reports month-end capitalization completion for every expected currency.");

        var statistics = await store.Advanced.FetchEventStoreStatistics(message.TenantId, cancellationToken);
        var progressRows = await store.Advanced.AllProjectionProgress(message.TenantId, cancellationToken);
        var trialBalanceProgress = progressRows
            .Where(row => row.ShardName.StartsWith(nameof(TrialBalanceReadModel), StringComparison.Ordinal))
            .MaxBy(row => row.Sequence);
        var watermark = statistics.EventSequenceNumber;
        if (trialBalanceProgress is null || trialBalanceProgress.Sequence < latestJournalPosition)
            throw new InvalidOperationException("Accounting period cannot close while the Finance trial balance projection is stale.");

        var trialBalance = await session.LoadAsync<TrialBalanceReadModel>(
            TrialBalanceReadModel.ProjectionId, cancellationToken);
        if (trialBalance?.Balances.Any(currency => currency.Value.Values.Sum() != 0) == true)
            throw new InvalidOperationException("Accounting period cannot close because the Finance trial balance is unbalanced.");

        var closedAt = timeProvider.GetUtcNow();
        var closed = new AccountingPeriodClosedEvent(
            message.TenantId, message.PeriodId, message.PeriodStart, message.PeriodEnd, closedAt,
            watermark, trialBalanceProgress.Sequence);
        var output = new AccountingPeriodClosedV1(
            message.TenantId, message.CorrelationId, message.PeriodId, message.PeriodStart, message.PeriodEnd, closedAt)
        {
            EventWatermark = watermark,
            TrialBalanceWatermark = trialBalanceProgress.Sequence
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
