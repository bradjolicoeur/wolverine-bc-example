namespace CoreBanking.Finance.Service;

public sealed record EndOfDayRunRequested(
    Guid JobId,
    string TenantId,
    DateTimeOffset RequestedAt,
    string ServiceActorId,
    string ServiceSubjectId,
    string ServiceIssuer,
    string InitiatorActor,
    string InitiatorSubjectId,
    string InitiatorIssuer);

public sealed record EndOfDayRunStarted(
    Guid JobId,
    string TenantId,
    DateTimeOffset RequestedAt,
    string ServiceActorId,
    string ServiceSubjectId,
    string ServiceIssuer,
    string InitiatorActor,
    string InitiatorSubjectId,
    string InitiatorIssuer);

public sealed class EndOfDayRun
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public DateTimeOffset RequestedAt { get; set; }
    public string ServiceActorId { get; set; } = string.Empty;
    public string ServiceSubjectId { get; set; } = string.Empty;
    public string ServiceIssuer { get; set; } = string.Empty;
    public string InitiatorActor { get; set; } = string.Empty;
    public string InitiatorSubjectId { get; set; } = string.Empty;
    public string InitiatorIssuer { get; set; } = string.Empty;

    public void Apply(EndOfDayRunStarted started)
    {
        Id = started.JobId;
        TenantId = started.TenantId;
        RequestedAt = started.RequestedAt;
        ServiceActorId = started.ServiceActorId;
        ServiceSubjectId = started.ServiceSubjectId;
        ServiceIssuer = started.ServiceIssuer;
        InitiatorActor = started.InitiatorActor;
        InitiatorSubjectId = started.InitiatorSubjectId;
        InitiatorIssuer = started.InitiatorIssuer;
    }
}
