using CoreBanking.DemoFixtures;
using CoreBanking.Party.Api.Domain;
using Xunit;
using PartyAggregate = CoreBanking.Party.Api.Domain.Party;

namespace CoreBanking.Tests;

public sealed class PartyDomainInvariantTests
{
    [Theory]
    [InlineData(true, "SYNTHETIC_APPROVED", "Eligible")]
    [InlineData(false, "SYNTHETIC_REJECTED", "Ineligible")]
    public void SyntheticKycDecisionDrivesThePartyEligibilityState(
        bool approved,
        string expectedReason,
        string expectedState)
    {
        var partyId = SyntheticTestData.IdFor($"party-kyc/{expectedReason}/party");
        var caseId = SyntheticTestData.IdFor($"party-kyc/{expectedReason}/case");
        var name = SyntheticTestData.PartyName(partyId, approved);
        var document = SyntheticTestData.PartyDocument(partyId, approved);
        var decision = SyntheticKycRules.Evaluate(name, document);
        var party = new PartyAggregate();
        var onboardingCase = new OnboardingCase { Id = caseId };

        onboardingCase.Apply(new OnboardingStarted(partyId, name, document, SyntheticTestData.EventTime));
        onboardingCase.Apply(new SyntheticKycCompleted(
            partyId, decision.Approved, decision.ReasonCode, SyntheticTestData.EventTime.AddMinutes(1)));
        party.Apply(new PartyRegistered(caseId, SyntheticTestData.EventTime));
        party.Apply(new PartyScreened(decision.Approved, decision.ReasonCode, SyntheticTestData.EventTime.AddMinutes(1)));

        Assert.Equal(approved, decision.Approved);
        Assert.Equal(expectedReason, decision.ReasonCode);
        Assert.Equal(partyId, onboardingCase.PartyId);
        Assert.Equal(name, onboardingCase.SyntheticName);
        Assert.Equal(document, onboardingCase.SyntheticDocument);
        Assert.True(onboardingCase.Completed);
        Assert.Equal(caseId, party.OnboardingCaseId);
        Assert.Equal(expectedState, party.State);
    }

    [Fact]
    public void SyntheticKycRejectsNonSyntheticInputsBeforeProducingADecision()
    {
        const string invalidName = "NOT-SYNTHETIC-NAME";
        const string invalidDocument = "NOT-SYNTHETIC-DOCUMENT";

        Assert.False(SyntheticKycRules.IsSynthetic(invalidName, invalidDocument));
        Assert.Throws<ArgumentException>(() => SyntheticKycRules.Evaluate(invalidName, invalidDocument));
    }
}
