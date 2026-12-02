using Xunit;

namespace CoreBanking.Tests;

public class ProjectIdentityCompatibilityTests
{
    [Fact]
    public void Renamed_service_projects_keep_their_legacy_clr_type_identities()
    {
        var accountType = typeof(CoreBanking.Accounts.Api.DepositAccount);
        var partyType = typeof(CoreBanking.Party.Api.Domain.Party);

        Assert.Equal("CoreBanking.Accounts.Api.DepositAccount", accountType.FullName);
        Assert.Equal("CoreBanking.Accounts.Api", accountType.Assembly.GetName().Name);
        Assert.Equal("CoreBanking.Party.Api.Domain.Party", partyType.FullName);
        Assert.Equal("CoreBanking.Party.Api", partyType.Assembly.GetName().Name);
    }
}
