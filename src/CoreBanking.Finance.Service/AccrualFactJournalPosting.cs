using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public sealed record AccrualJournalFact(
    string TenantId,
    Guid CorrelationId,
    Guid AccountId,
    Guid ProductId,
    int ProductVersion,
    Guid SourceEventId,
    DateOnly BusinessDate,
    decimal Amount,
    string Currency,
    string SourceFactType,
    DateTimeOffset? SourceEventTimestamp,
    long? SourceStreamVersion,
    string? OperationKey);

public static class AccrualFactJournalPosting
{
    public static void ValidateContext(AccrualJournalFact fact, Envelope envelope, BankTenantRegistry tenants)
    {
        var headers = envelope.Headers;
        if (string.IsNullOrWhiteSpace(fact.TenantId) ||
            fact.CorrelationId == Guid.Empty ||
            fact.AccountId == Guid.Empty ||
            fact.ProductId == Guid.Empty ||
            fact.ProductVersion <= 0 ||
            fact.SourceEventId == Guid.Empty ||
            fact.BusinessDate == default ||
            fact.Amount < 0 ||
            decimal.Round(fact.Amount, 2) != fact.Amount ||
            fact.Currency is not ("USD" or "CAD" or "EUR") ||
            fact.SourceEventTimestamp is { } sourceTimestamp && sourceTimestamp == default ||
            fact.SourceStreamVersion is <= 0 ||
            envelope.TenantId != fact.TenantId ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != fact.TenantId ||
            !headers.TryGetValue("issuer", out var issuer) || issuer != "rabbitmq" ||
            tenants.FindByTenant(tenant) is null ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "service" ||
            !headers.TryGetValue("actor", out var actor) || actor != "CoreBanking.Accruals.Service" ||
            !headers.TryGetValue("actor_id", out var actorId) || actorId != "accruals-service" ||
            !headers.TryGetValue("authenticated_service_id", out var serviceId) || serviceId != "accruals-service" ||
            headers.ContainsKey("service_token") ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Accruals.Service" ||
            envelope.Source != publisher)
            throw new InvalidOperationException("Untrusted accrual fact tenant, publisher, actor, or contract context.");
    }

    public static async Task<IStartStream?> PostAsync(
        AccrualJournalFact fact,
        Envelope envelope,
        IDocumentSession session,
        BankTenantRegistry tenants,
        ILogger<GLJournalTransaction> logger,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ValidateContext(fact, envelope, tenants);
        if (session.TenantId != fact.TenantId)
            throw new InvalidOperationException("Finance session tenant does not match the accrual fact.");

        var existing = await session.Events.AggregateStreamAsync<GLJournalTransaction>(
            fact.SourceEventId, token: cancellationToken);
        if (existing is not null)
        {
            if (existing.SourceEventId == fact.SourceEventId) return null;
            throw new InvalidOperationException("The source event id is already used by a different GL journal.");
        }

        GLJournalLine[] lines = fact.SourceFactType switch
        {
            "InterestAccruedV1" =>
            [
                new GLJournalLine("interest-expense", fact.Amount),
                new GLJournalLine("deposit-liability", -fact.Amount)
            ],
            "FeeAssessedV1" =>
            [
                new GLJournalLine("deposit-liability", fact.Amount),
                new GLJournalLine("fee-income", -fact.Amount)
            ],
            _ => throw new InvalidOperationException("Unsupported accrual fact type.")
        };

        var posted = new GLJournalPosted(
            fact.AccountId,
            fact.Currency,
            lines,
            timeProvider.GetUtcNow(),
            fact.ProductId,
            fact.ProductVersion,
            fact.BusinessDate,
            fact.SourceEventId,
            fact.SourceEventId,
            fact.SourceFactType,
            fact.OperationKey,
            fact.SourceEventTimestamp,
            fact.SourceStreamVersion);
        GLJournalTransaction.ValidateForPosting(posted);

        session.LastModifiedBy = "accruals-service";
        session.CorrelationId = fact.CorrelationId.ToString("D");
        session.CausationId = fact.SourceEventId.ToString("D");
        session.SetHeader("service_actor_id", "accruals-service");
        session.SetHeader("service_issuer", "rabbitmq");
        foreach (var key in new[] { "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "publisher" })
            session.SetHeader(key, envelope.Headers[key]!);
        if (envelope.Headers.TryGetValue("source_event_id", out var sourceEventId))
            session.SetHeader("source_event_id", sourceEventId!);

        logger.LogInformation(
            "Recording balanced {SourceFactType} journal for source event {SourceEventId}, tenant {TenantId}",
            fact.SourceFactType, fact.SourceEventId, fact.TenantId);
        return MartenOps.StartStream<GLJournalTransaction>(fact.SourceEventId, posted);
    }

}
