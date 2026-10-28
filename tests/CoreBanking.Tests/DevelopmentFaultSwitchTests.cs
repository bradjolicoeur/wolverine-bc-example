using CoreBanking.ServiceDefaults;
using Xunit;

namespace CoreBanking.Tests;

public sealed class DevelopmentFaultSwitchTests
{
    [Theory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, false)]
    [InlineData("Staging", true, false)]
    public void Fault_switch_requires_development_and_explicit_configuration(
        string environment, bool configured, bool expected) =>
        Assert.Equal(expected, DevelopmentFaultSwitch.IsEnabled(environment, configured));

    [Fact]
    public void Fault_switch_is_scoped_and_consumed_once()
    {
        var faults = new DevelopmentFaultSwitch(enabled: true);

        Assert.True(faults.Arm("demobank:2024-02-29:Daily:calc-v1"));
        Assert.False(faults.Arm("another-target"));
        Assert.False(faults.TryConsume("demobank:2024-03-01:Daily:calc-v1"));
        Assert.True(faults.TryConsume("demobank:2024-02-29:Daily:calc-v1"));
        Assert.False(faults.TryConsume("demobank:2024-02-29:Daily:calc-v1"));
        Assert.Equal(new DevelopmentFaultState(true, false, 1), faults.State());
    }

    [Fact]
    public void Disabled_fault_switch_cannot_be_armed_or_consumed()
    {
        var faults = new DevelopmentFaultSwitch(enabled: false);

        Assert.False(faults.Arm());
        Assert.False(faults.TryConsume());
        Assert.Equal(new DevelopmentFaultState(false, false, 0), faults.State());
    }
}
