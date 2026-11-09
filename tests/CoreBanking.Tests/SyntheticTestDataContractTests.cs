using Xunit;

namespace CoreBanking.Tests;

public sealed class SyntheticTestDataContractTests
{
    [Fact]
    public void DomainBuildersUseStableSyntheticTenantTimeAndIdentities()
    {
        var first = SyntheticTestData.OpenedAccount("fixture-contract");
        var second = SyntheticTestData.OpenedAccount("fixture-contract");

        Assert.Equal(SyntheticTestData.DemoBankTenant, first.TenantId);
        Assert.Equal(SyntheticTestData.BusinessDate, first.BusinessDate);
        Assert.Equal(SyntheticTestData.EventTime, first.OpenedAt);
        Assert.Equal(first, second);
        Assert.Equal(first.Terms, second.Terms);
        Assert.Equal(SyntheticTestData.IdFor("fixture-contract/account"), first.AccountId);
        Assert.Equal(SyntheticTestData.IdFor("fixture-contract/party").ToString("D"), first.PartyId);
        Assert.Equal(SyntheticTestData.IdFor("fixture-contract/product"), first.Terms!.ProductId);
        Assert.NotEqual(
            SyntheticTestData.IdFor("fixture-contract/account"),
            SyntheticTestData.IdFor("another-fixture/account"));
    }

    [Fact]
    public void JournalBuilderKeepsReplayIdentityAndOccurrenceStable()
    {
        var first = SyntheticTestData.JournalPosted("fixture-replay", 100m, -100m);
        var replay = SyntheticTestData.JournalPosted("fixture-replay", 100m, -100m);

        Assert.Equal(first.AccountId, replay.AccountId);
        Assert.Equal(first.ProductId, replay.ProductId);
        Assert.Equal(first.SourceEventId, replay.SourceEventId);
        Assert.Equal(first.TransactionId, replay.TransactionId);
        Assert.Equal(first.PostedAt, replay.PostedAt);
        Assert.Equal(first.Lines, replay.Lines);
        Assert.Equal(SyntheticTestData.EventTime, first.PostedAt);
        Assert.Equal(SyntheticTestData.BusinessDate, first.BusinessDate);
        Assert.Equal(SyntheticTestData.IdFor("fixture-replay/source-event"), first.SourceEventId);
    }

    [Fact]
    public void DemoIdentityRejectsRealmNamesOutsideTheSyntheticFixtureAllowlist()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DemoIdentity.Load("../demobank"));
        Assert.Throws<ArgumentOutOfRangeException>(() => DemoIdentity.Load("production"));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticTestData.RealmFixturePath("../demobank"));
        Assert.True(SyntheticTestData.IsApprovedRealm(SyntheticTestData.DemoBankTenant));
        Assert.True(SyntheticTestData.IsApprovedRealm(SyntheticTestData.HarborCreditUnionTenant));
    }

    [Fact]
    public void IntegrationScopesRemainUniqueAndPartyFixturesRemainValid()
    {
        var partyId = SyntheticTestData.NewEntityId();
        var secondPartyId = SyntheticTestData.NewEntityId();

        Assert.NotEqual(partyId, secondPartyId);
        Assert.NotEqual(
            SyntheticTestData.NewUniqueResourceName("queue"),
            SyntheticTestData.NewUniqueResourceName("queue"));
        Assert.True(CoreBanking.DemoFixtures.SyntheticKycRules.IsValidInput(
            SyntheticTestData.PartyName(partyId, approved: true), SyntheticTestData.PartyDocument(partyId, approved: true)));
        Assert.StartsWith("DEMO-APPROVE-", SyntheticTestData.PartyDocument(partyId, approved: true));
    }
}
