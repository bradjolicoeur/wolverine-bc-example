using CoreBanking.Finance.Contracts;
using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service;

public static class EndOfDayRunHandler
{
    public static void Before(
        EndOfDayRunRequested message, Envelope envelope, BankTenantRegistry tenants, IMessageContext context) =>
        ValidateContext(message, envelope, tenants, context.TenantId, context.TenantId);

    public static async Task<IStartStream?> Handle(
        EndOfDayRunRequested message, Envelope envelope, IDocumentSession session,
        BankTenantRegistry tenants, DevelopmentFaultSwitch demoFaultSwitch,
        ILogger logger, CancellationToken cancellationToken)
    {
        ValidateContext(message, envelope, tenants, session.TenantId, envelope.TenantId);
        if (demoFaultSwitch.TryConsume(message.TenantId))
        {
            logger.LogWarning("Development-only EOD fault injected once; the durable message will use the configured retry policy.");
            throw new DevelopmentDemoFaultException();
        }

        var existing = await session.Events.AggregateStreamAsync<EndOfDayRun>(message.JobId, token: cancellationToken);
        if (existing is not null) return null;

        session.LastModifiedBy = message.ServiceActorId;
        session.CorrelationId = envelope.CorrelationId;
        session.CausationId = envelope.Headers["causation_id"]!;
        foreach (var key in new[]
        {
            "actor_kind", "service_actor_id", "service_subject_id", "service_issuer", "tenant_id",
            "initiator_actor", "initiator_actor_id", "initiator_issuer", "publisher"
        })
            session.SetHeader(key, envelope.Headers[key]!);

        return MartenOps.StartStream<EndOfDayRun>(message.JobId, new EndOfDayRunStarted(
            message.JobId, message.TenantId, message.RequestedAt, message.ServiceActorId, message.ServiceSubjectId,
            message.ServiceIssuer, message.InitiatorActor, message.InitiatorSubjectId, message.InitiatorIssuer));
    }

    public static void ValidateContext(
        EndOfDayRunRequested message, Envelope envelope, BankTenantRegistry tenants, string? sessionTenant, string? contextTenant)
    {
        var headers = envelope.Headers;
        var bank = tenants.FindByTenant(message.TenantId);
        if (message.JobId == Guid.Empty || message.TenantId != envelope.TenantId ||
            message.TenantId != sessionTenant || message.TenantId != contextTenant || bank is null ||
            bank.Issuer != message.ServiceIssuer || message.ServiceActorId != "finance-jobs" ||
            string.IsNullOrWhiteSpace(message.ServiceSubjectId) || string.IsNullOrWhiteSpace(message.InitiatorActor) ||
            string.IsNullOrWhiteSpace(message.InitiatorSubjectId) || !tenants.IsKnown(message.TenantId, message.InitiatorIssuer) ||
            !headers.TryGetValue("authenticated_service_id", out var transportActor) || transportActor != "finance-service" ||
            !headers.TryGetValue("actor_kind", out var actorKind) || actorKind != "service" ||
            !headers.TryGetValue("service_actor_id", out var serviceActor) || serviceActor != message.ServiceActorId ||
            !headers.TryGetValue("service_subject_id", out var serviceSubject) || serviceSubject != message.ServiceSubjectId ||
            !headers.TryGetValue("service_issuer", out var serviceIssuer) || serviceIssuer != message.ServiceIssuer ||
            !headers.TryGetValue("tenant_id", out var tenant) || tenant != message.TenantId ||
            !headers.TryGetValue("initiator_actor", out var initiator) || initiator != message.InitiatorActor ||
            !headers.TryGetValue("initiator_actor_id", out var initiatorId) || initiatorId != message.InitiatorSubjectId ||
            !headers.TryGetValue("initiator_issuer", out var initiatorIssuer) || initiatorIssuer != message.InitiatorIssuer ||
            !headers.TryGetValue("publisher", out var publisher) || publisher != "CoreBanking.Finance.Service" ||
            envelope.Source != publisher ||
            !headers.TryGetValue("causation_id", out var causation) || string.IsNullOrWhiteSpace(causation))
            throw new InvalidOperationException("Untrusted EOD service, tenant, operation, or audit context.");
    }
}
