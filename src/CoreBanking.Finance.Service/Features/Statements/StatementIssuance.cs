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

    public static async Task<StatementSnapshot> BuildSnapshotAsync(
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
        if (session.TenantId != tenantId)
            throw new InvalidOperationException("Finance session tenant does not match statement snapshot request.");
        await using var capture = await FinanceJournalFence.TryCaptureAsync(store, tenantId, cancellationToken);
        if (capture is null)
            throw new InvalidOperationException("A statement cannot be issued while Finance journals are in flight; retry after they commit.");
        var snapshot = capture.Session;
        var closedPeriods = await snapshot.Events.QueryAllRawEvents()
            .Where(e => e.EventTypeName == "accounting_period_closed_event").ToListAsync(cancellationToken);
        if (!closedPeriods.Select(e => (AccountingPeriodClosedEvent)e.Data).Any(period =>
                period.TenantId == tenantId && period.PeriodStart == periodStart && period.PeriodEnd == periodEnd))
            throw new InvalidOperationException("A statement can only be issued for a closed accounting period.");

        var schema = store.Options.Events.DatabaseSchemaName;
        var progress = (await snapshot.QueryAsync<long>(
            $"select last_seq_id from {schema}.mt_event_progression where name = ?", cancellationToken,
            nameof(TrialBalanceReadModel) + ":All")).Cast<long?>().SingleOrDefault();
        var currentBalance = await snapshot.LoadAsync<TrialBalanceReadModel>(
            TrialBalanceReadModel.ProjectionId, cancellationToken);
        var events = await snapshot.Events.QueryAllRawEvents()
            .Where(e => e.EventTypeName == "gl_journal_posted" && e.Sequence <= capture.EventWatermark)
            .ToListAsync(cancellationToken);
        var watermark = FinanceEventWatermarks.LatestSequence<GLJournalPosted>(events);
        if (progress is null || currentBalance is null)
            throw new InvalidOperationException("A statement requires a present Finance trial balance projection.");
        if (progress.Value < watermark)
            throw new InvalidOperationException("A statement cannot be issued while the Finance trial balance projection is stale.");
        if (currentBalance.Balances.Any(currency => currency.Value.Values.Sum() != 0))
            throw new InvalidOperationException("A statement cannot be issued while the Finance trial balance is unbalanced.");

        return CalculateSnapshot(events, watermark, progress.Value, accountId, productId, productVersion,
            periodStart, periodEnd);
    }

    public static StatementSnapshot CalculateSnapshot(IEnumerable<IEvent> events, long watermark,
        long projectionWatermark, Guid accountId, Guid productId, int productVersion,
        DateOnly periodStart, DateOnly periodEnd)
    {
        var journals = events.Where(e => e.Sequence <= watermark && e.Data is GLJournalPosted posted &&
            posted.AccountId == accountId).ToArray();
        var currencies = journals.Select(e => ((GLJournalPosted)e.Data).Currency)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (currencies.Length != 1)
            throw new InvalidOperationException("A statement requires Finance journal evidence with one consistent currency.");
        var currency = currencies[0];
        var liabilityJournals = journals.Where(e => ((GLJournalPosted)e.Data).Lines.Any(l => l.Account == "deposit-liability")).ToArray();
        var lines = liabilityJournals.SelectMany(e =>
        {
            var posted = (GLJournalPosted)e.Data;
            if (posted.BusinessDate is not { } date || date < periodStart || date > periodEnd)
                return Enumerable.Empty<StatementJournalLine>();
            return posted.Lines.Where(l => l.Account == "deposit-liability")
                .Select(l => new StatementJournalLine(posted.SourceEventId == Guid.Empty ? e.Id : posted.SourceEventId,
                    posted.TransactionId, date, currency, l.Account, -l.Amount));
        }).OrderBy(l => l.BusinessDate).ThenBy(l => l.SourceEventId).ThenBy(l => l.Account, StringComparer.Ordinal).ToArray();

        StatementBalanceSnapshot? balances = null;
        var openings = journals.Select(e => (GLJournalPosted)e.Data)
            .Where(j => j.SourceFactType == nameof(CoreBanking.Accounts.Contracts.AccountOpened)).ToArray();
        if (openings.Length == 1 && openings[0].ProductId == productId && openings[0].ProductVersion == productVersion &&
            openings[0].Currency == currency && openings[0].BusinessDate is { } openingDate && openingDate <= periodEnd &&
            liabilityJournals.All(e => ((GLJournalPosted)e.Data).BusinessDate is not null))
        {
            var datedLiabilityJournals = liabilityJournals.Select(e => (GLJournalPosted)e.Data).ToArray();
            var hasPreOpeningHistory = datedLiabilityJournals.Any(j =>
                j.SourceFactType != nameof(CoreBanking.Accounts.Contracts.AccountOpened) && j.BusinessDate < openingDate);
            if (!hasPreOpeningHistory)
            {
                decimal Signed(GLJournalPosted journal) => -journal.Lines.Where(l => l.Account == "deposit-liability").Sum(l => l.Amount);
                var openingBalance = datedLiabilityJournals.Where(j => j.BusinessDate < periodStart).Sum(Signed);
                var closingBalance = openingBalance + lines.Sum(l => l.Amount);
                var directClosing = datedLiabilityJournals.Where(j => j.BusinessDate <= periodEnd).Sum(Signed);
                if (closingBalance == directClosing)
                    balances = new StatementBalanceSnapshot(openingBalance, closingBalance);
            }
        }

        var snapshot = new StatementSnapshot(watermark, projectionWatermark, currency, lines, balances);
        snapshot.Validate(currency);
        return snapshot;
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

        var stream = await session.Events.FetchForWriting<StatementArtifact>(message.StatementId, cancellationToken);
        var artifact = stream.Aggregate ?? throw new InvalidOperationException("The statement to correct does not exist.");
        if (artifact.TenantId != message.TenantId)
            throw new InvalidOperationException("Statement belongs to a different tenant.");

        var snapshot = await BuildSnapshotAsync(
            session, store, message.TenantId, artifact.AccountId, artifact.ProductId, artifact.ProductVersion,
            artifact.PeriodStart, artifact.PeriodEnd, cancellationToken);
        if (snapshot.Currency != artifact.Currency)
            throw new InvalidOperationException("Reissue cannot change the original statement currency provenance.");
        var issued = CreateRevisionEvent(
            message.TenantId, message.StatementId, artifact.AccountId, artifact.ProductId, artifact.ProductVersion,
            snapshot.Currency, artifact.PeriodStart, artifact.PeriodEnd, artifact.CurrentRevision + 1,
            artifact.CurrentRevision, message.Reason, snapshot, timeProvider);
        await PublishAvailableAsync(message, issued, context);
        SetAudit(session, message.CorrelationId, envelope);
        stream.AppendOne(issued);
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
        StatementSnapshot snapshot,
        TimeProvider timeProvider)
    {
        snapshot.Validate(currency);
        if (snapshot.Lines.Any(line => line.BusinessDate < periodStart || line.BusinessDate > periodEnd))
            throw new InvalidOperationException("Statement movements must be within the inclusive revision period.");
        return new(tenantId, statementId, accountId, productId, productVersion, currency, periodStart, periodEnd,
            revision, replacesRevision, correctionReason, timeProvider.GetUtcNow(), snapshot.EventWatermark,
            snapshot.ProjectionWatermark, snapshot.Lines) { Balances = snapshot.Balances };
    }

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
