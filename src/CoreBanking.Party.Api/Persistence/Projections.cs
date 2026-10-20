using JasperFx.Events;

using CoreBanking.Party.Api.Domain;
using Marten.Events;
using Marten.Events.Projections;

namespace CoreBanking.Party.Api.Persistence;

public sealed class OnboardingStatus
{
    public Guid Id { get; set; }
    public Guid PartyId { get; set; }
    public Guid OnboardingCaseId { get; set; }
    public string State { get; set; } = "Pending";
    public string? ReasonCode { get; set; }
    public long LastUpdatedVersion { get; set; }
    public long LastUpdatedPosition { get; set; }
}

public sealed class OnboardingStatusProjection : Marten.Events.Aggregation.SingleStreamProjection<OnboardingStatus, Guid>
{
    public void Apply(IEvent<PartyRegistered> registered, OnboardingStatus status)
    {
        status.Id = registered.StreamId;
        status.PartyId = registered.StreamId;
        status.OnboardingCaseId = registered.Data.OnboardingCaseId;
        status.LastUpdatedVersion = registered.Version;
        status.LastUpdatedPosition = registered.Sequence;
    }

    public void Apply(IEvent<PartyScreened> screened, OnboardingStatus status)
    {
        status.State = screened.Data.Approved ? "Eligible" : "Ineligible";
        status.ReasonCode = screened.Data.ReasonCode;
        status.LastUpdatedVersion = screened.Version;
        status.LastUpdatedPosition = screened.Sequence;
    }
}
