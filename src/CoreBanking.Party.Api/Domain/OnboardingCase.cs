namespace CoreBanking.Party.Api.Domain;

public sealed class OnboardingCase
{
    public Guid Id { get; set; }
    public int Version { get; set; }
    public Guid PartyId { get; set; }
    public string SyntheticName { get; set; } = "";
    public string SyntheticDocument { get; set; } = "";
    public bool Completed { get; set; }
    public void Apply(OnboardingStarted started)
    {
        PartyId = started.PartyId;
        SyntheticName = started.SyntheticName;
        SyntheticDocument = started.SyntheticDocument;
    }
    public void Apply(SyntheticKycCompleted completed) => Completed = true;
}

public sealed record OnboardingStarted(Guid PartyId, string SyntheticName, string SyntheticDocument, DateTimeOffset StartedAt);
public sealed record SyntheticKycCompleted(Guid PartyId, bool Approved, string ReasonCode, DateTimeOffset CompletedAt);
