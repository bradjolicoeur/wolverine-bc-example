using CoreBanking.AppHost;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CoreBanking.Tests;

public sealed class CritterWatchConfigurationTests
{
    [Fact]
    public void LicenseKeyMapsNormalizedConfigurationToChildEnvironmentName()
    {
        const string sentinel = "isolated-test-sentinel";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JasperFx:LicenseKey"] = sentinel
            })
            .Build();

        var environmentOverride = CritterWatchLicenseKeyPropagation.GetEnvironmentOverride(configuration);

        Assert.Equal("JASPERFX__LICENSEKEY", environmentOverride?.Key);
        Assert.Equal(sentinel, environmentOverride?.Value);
    }

    [Fact]
    public void LicenseKeyPropagationIsOmittedWhenNoKeyIsConfigured()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

        Assert.Null(CritterWatchLicenseKeyPropagation.GetEnvironmentOverride(configuration));
    }
}
