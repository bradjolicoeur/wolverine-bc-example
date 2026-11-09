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

    [Theory]
    [InlineData("Ada", "DEMO-APPROVE-001", true)]
    [InlineData("O'Connor", "REF-001", false)]
    [InlineData("李", "1", false)]
    public void OrdinaryNamesAndReferencesUseTheSameSimulatedDecision(string name, string document, bool approved)
    {
        Assert.True(SyntheticKycRules.IsValidInput(name, document));
        Assert.Equal(approved, SyntheticKycRules.Evaluate(name, document).Approved);
    }

    [Theory]
    [InlineData(null, "REF-001")]
    [InlineData("", "REF-001")]
    [InlineData(" ", "REF-001")]
    [InlineData("Ada\nExample", "REF-001")]
    [InlineData("Ada", null)]
    [InlineData("Ada", "")]
    [InlineData("Ada", " ")]
    [InlineData("Ada", "REF-\t001")]
    public void KycRejectsMissingOrControlCharacterInputsBeforeProducingADecision(string? name, string? document)
    {
        Assert.False(SyntheticKycRules.IsValidInput(name, document));
        Assert.Throws<ArgumentException>(() => SyntheticKycRules.Evaluate(name!, document!));
    }

    [Fact]
    public void KycPreservesInputLengthBounds()
    {
        Assert.True(SyntheticKycRules.IsValidInput(new string('a', 128), new string('1', 128)));
        Assert.False(SyntheticKycRules.IsValidInput(new string('a', 129), "REF"));
        Assert.False(SyntheticKycRules.IsValidInput("Ada", new string('1', 129)));
    }
}
