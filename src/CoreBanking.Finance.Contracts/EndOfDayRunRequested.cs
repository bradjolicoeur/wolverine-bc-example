using Wolverine.Attributes;

namespace CoreBanking.Finance.Contracts;

[MessageIdentity("CoreBanking.Finance.Service.EndOfDayRunRequested")]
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
