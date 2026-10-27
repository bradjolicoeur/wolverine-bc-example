using CoreBanking.Finance.Contracts.V1;
using CoreBanking.Finance.Service.Persistence;
using JasperFx.Events;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class StatementIssuance
{
    public static void ValidateCommand(
        string tenantId,
        Guid correlationId,
        Guid statementId,
        Envelope envelope,
        CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
        string? contextTenant)
    {
        var headers = envelope.Headers;
        if (string.IsNullOrWhiteSpace(tenantId) || correlationId == Guid.Empty || statementId == Guid.Empty ||
            envelope.TenantId != tenantId || contextTenant != tenantId ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "finance-service" ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "human" ||
            !headers.TryGetValue("actor", out var actor) || string.IsNullOrWhiteSpace(actor) ||
            !headers.TryGetValue("actor_id", out var subject) || string.IsNullOrWhiteSpace(subject) ||
            !headers.TryGetValue("issuer", out var issuer) || !tenants.IsKnown(tenantId, issuer) ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != tenantId ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Finance.Service" ||
            envelope.Source != publisher)
            throw new InvalidOperationException("Invalid or untrusted statement request.");
    }

    public static async Task<(long EventWatermark, long ProjectionWatermark, string Currency, StatementJournalLine[] Lines)> BuildSnapshotAsync(
        IDocumentSession session,
        IDocumentStore store,
        string tenantId,
        Guid accountId,
        Guid productId,
        int productVersion,
        DateOnly periodStart,
        DateOnly periodEnd,
        CancellationToken cancellationToken)
    {
        var closedPeriods = await session.Events.QueryRawEventDataOnly<AccountingPeriodClosedEvent>()
            .Where(period => period.TenantId == tenantId &&
                             period.PeriodStart == periodStart &&
                             period.PeriodEnd == periodEnd)
            .ToListAsync(cancellationToken);
        if (closedPeriods.Count == 0)
            throw new InvalidOperationException("A statement can only be issued for a closed accounting period.");

        var events = await session.Events.QueryAllRawEvents().ToListAsync(cancellationToken);
        var latestJournalPosition = FinanceEventWatermarks.LatestSequence<GLJournalPosted>(events);
        var progressRows = await store.Advanced.AllProjectionProgress(tenantId, cancellationToken);
        var progress = progressRows
            .Where(row => row.ShardName.StartsWith(nameof(TrialBalanceReadModel), StringComparison.Ordinal))
            .MaxBy(row => row.Sequence);
        if (progress is null || progress.Sequence < latestJournalPosition)
            throw new InvalidOperationException("A statement cannot be issued while the Finance trial balance projection is stale.");

        var currentBalance = await session.LoadAsync<TrialBalanceReadModel>(
            TrialBalanceReadModel.ProjectionId, cancellationToken);
        if (currentBalance?.Balances.Any(currency => currency.Value.Values.Sum() != 0) == true)
            throw new InvalidOperationException("A statement cannot be issued while the Finance trial balance is unbalanced.");
        var watermark = latestJournalPosition;
        var accountJournals = events
            .Where(@event => @event.Sequence <= watermark && @event.Data is GLJournalPosted posted &&
                             posted.AccountId == accountId && posted.ProductId == productId &&
                             posted.ProductVersion == productVersion)
            .ToArray();
        var currencies = accountJournals
            .Select(@event => ((GLJournalPosted)@event.Data).Currency)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (currencies.Length != 1)
            throw new InvalidOperationException("A statement requires a Finance opening journal with one consistent currency.");
        var currency = currencies[0];
        var lines = accountJournals
            .SelectMany(@event =>
            {
                var posted = (GLJournalPosted)@event.Data;
                if (posted.BusinessDate is not { } date ||
                    date < periodStart || date > periodEnd)
                    return Enumerable.Empty<StatementJournalLine>();

                var sourceEventId = posted.SourceEventId == Guid.Empty ? @event.Id : posted.SourceEventId;
                return posted.Lines
                    .Where(line => line.Account == "deposit-liability")
                    .Select(line => new StatementJournalLine(
                        sourceEventId, posted.TransactionId, date, posted.Currency, line.Account, -line.Amount));
            })
            .OrderBy(line => line.BusinessDate)
            .ThenBy(line => line.SourceEventId)
            .ThenBy(line => line.Account, StringComparer.Ordinal)
            .ToArray();

        return (watermark, progress.Sequence, currency, lines);
    }

    public static async Task<IStartStream?> IssueAsync(
        IssueStatementV1 message,
        Envelope envelope,
        IDocumentSession session,
        IDocumentStore store,
        CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
        IMessageContext context,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ValidateCommand(message.TenantId, message.CorrelationId, message.StatementId, envelope, tenants, context.TenantId);
        if (message.ContractVersion != 1 || message.AccountId == Guid.Empty ||
            message.ProductId == Guid.Empty || message.ProductVersion <= 0 ||
            message.PeriodStart == default || message.PeriodEnd < message.PeriodStart ||
            message.PeriodEnd.DayNumber - message.PeriodStart.DayNumber >= 366)
            throw new InvalidOperationException("Invalid statement request.");
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match statement request.");

        var existing = await session.Events.AggregateStreamAsync<StatementArtifact>(
            message.StatementId, token: cancellationToken);
        if (existing is not null)
        {
            if (existing.TenantId == message.TenantId && existing.AccountId == message.AccountId &&
                existing.ProductId == message.ProductId && existing.ProductVersion == message.ProductVersion &&
                existing.PeriodStart == message.PeriodStart && existing.PeriodEnd == message.PeriodEnd)
                return null;
            throw new InvalidOperationException("Statement identifier was already used for a different account or period.");
        }

        var snapshot = await BuildSnapshotAsync(
            session, store, message.TenantId, message.AccountId, message.ProductId, message.ProductVersion,
            message.PeriodStart, message.PeriodEnd, cancellationToken);
        var issued = CreateRevisionEvent(
            message.TenantId, message.StatementId, message.AccountId, message.ProductId, message.ProductVersion,
            snapshot.Currency, message.PeriodStart, message.PeriodEnd, 1, null, null, snapshot, timeProvider);
        await PublishAvailableAsync(message, issued, context);
        SetAudit(session, message.CorrelationId, envelope);
        return MartenOps.StartStream<StatementArtifact>(message.StatementId, issued);
    }

    public static async Task ReissueAsync(
        ReissueStatementV1 message,
        Envelope envelope,
        IDocumentSession session,
        IDocumentStore store,
        CoreBanking.ServiceDefaults.BankTenantRegistry tenants,
        IMessageContext context,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ValidateCommand(message.TenantId, message.CorrelationId, message.StatementId, envelope, tenants, context.TenantId);
        if (message.ContractVersion != 1 || string.IsNullOrWhiteSpace(message.Reason) || message.Reason.Length > 256)
            throw new InvalidOperationException("A correction statement requires a bounded reason.");
        if (session.TenantId != message.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match statement correction.");

        var artifact = await session.Events.AggregateStreamAsync<StatementArtifact>(
            message.StatementId, token: cancellationToken)
            ?? throw new InvalidOperationException("The statement to correct does not exist.");
        if (artifact.TenantId != message.TenantId)
            throw new InvalidOperationException("Statement belongs to a different tenant.");

        var snapshot = await BuildSnapshotAsync(
            session, store, message.TenantId, artifact.AccountId, artifact.ProductId, artifact.ProductVersion,
            artifact.PeriodStart, artifact.PeriodEnd, cancellationToken);
        var issued = CreateRevisionEvent(
            message.TenantId, message.StatementId, artifact.AccountId, artifact.ProductId, artifact.ProductVersion,
            snapshot.Currency, artifact.PeriodStart, artifact.PeriodEnd, artifact.CurrentRevision + 1,
            artifact.CurrentRevision, message.Reason, snapshot, timeProvider);
        await PublishAvailableAsync(message, issued, context);
        SetAudit(session, message.CorrelationId, envelope);
        session.Events.Append(message.StatementId, issued);
    }

    public static StatementRevisionIssuedEvent CreateRevisionEvent(
        string tenantId,
        Guid statementId,
        Guid accountId,
        Guid productId,
        int productVersion,
        string currency,
        DateOnly periodStart,
        DateOnly periodEnd,
        int revision,
        int? replacesRevision,
        string? correctionReason,
        (long EventWatermark, long ProjectionWatermark, string Currency, StatementJournalLine[] Lines) snapshot,
        TimeProvider timeProvider) =>
        new(tenantId, statementId, accountId, productId, productVersion, currency, periodStart, periodEnd,
            revision, replacesRevision, correctionReason, timeProvider.GetUtcNow(), snapshot.EventWatermark,
            snapshot.ProjectionWatermark, snapshot.Lines);

    private static async Task PublishAvailableAsync(
        IssueStatementV1 message, StatementRevisionIssuedEvent issued, IMessageContext context) =>
        await context.PublishAsync(new StatementAvailableV1(
            message.TenantId, message.CorrelationId, message.StatementId, message.AccountId,
            message.ProductId, message.ProductVersion, message.PeriodStart, message.PeriodEnd,
            issued.IssuedAt, issued.EventWatermark, issued.Currency)
        {
            Revision = issued.Revision,
            ReplacesRevision = issued.ReplacesRevision,
            ProjectionWatermark = issued.ProjectionWatermark
        }, new DeliveryOptions { TenantId = message.TenantId });

    private static async Task PublishAvailableAsync(
        ReissueStatementV1 message, StatementRevisionIssuedEvent issued, IMessageContext context) =>
        await context.PublishAsync(new StatementAvailableV1(
            message.TenantId, message.CorrelationId, message.StatementId, issued.AccountId,
            issued.ProductId, issued.ProductVersion, issued.PeriodStart, issued.PeriodEnd,
            issued.IssuedAt, issued.EventWatermark, issued.Currency)
        {
            Revision = issued.Revision,
            ReplacesRevision = issued.ReplacesRevision,
            ProjectionWatermark = issued.ProjectionWatermark
        }, new DeliveryOptions { TenantId = message.TenantId });

    private static void SetAudit(IDocumentSession session, Guid correlationId, Envelope envelope)
    {
        session.LastModifiedBy = envelope.Headers["actor"];
        session.CorrelationId = correlationId.ToString("D");
        session.CausationId = envelope.Id.ToString();
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher" })
            session.SetHeader(key, envelope.Headers[key]!);
    }
}
