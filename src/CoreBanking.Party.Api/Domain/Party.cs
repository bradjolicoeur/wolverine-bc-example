namespace CoreBanking.Party.Api.Domain;

public sealed class Party
{
    public Guid Id { get; set; }
    public int Version { get; set; }
    public Guid OnboardingCaseId { get; set; }
    public string State { get; set; } = "Pending";
    public DateTimeOffset? EligibilityDecisionAt { get; set; }
    public void Apply(PartyRegistered registered) => OnboardingCaseId = registered.OnboardingCaseId;
    public void Apply(PartyScreened screened)
    {
        State = screened.Approved ? "Eligible" : "Ineligible";
        EligibilityDecisionAt = screened.ScreenedAt;
    }
}

public sealed record PartyRegistered(Guid OnboardingCaseId, DateTimeOffset RegisteredAt);
public sealed record PartyScreened(bool Approved, string ReasonCode, DateTimeOffset ScreenedAt);
