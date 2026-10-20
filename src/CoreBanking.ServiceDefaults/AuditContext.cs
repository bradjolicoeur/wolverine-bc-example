namespace CoreBanking.ServiceDefaults;

public sealed record AuditActor(string Kind, string SubjectId, string? Issuer);

public sealed record AuditContext(
    AuditActor Actor,
    string TenantId,
    string CorrelationId,
    string CausationId,
    AuditActor? Initiator = null);
