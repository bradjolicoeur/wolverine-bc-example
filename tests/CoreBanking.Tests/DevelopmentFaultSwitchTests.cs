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

    [Fact]
    public void Demo_fault_retry_delay_defaults_to_the_existing_cooldown()
    {
        Assert.Equal(
            TimeSpan.FromMilliseconds(50),
            DevelopmentDemoFaultRetryPolicy.ResolveFirstRetryDelay(enabled: true, configuredMilliseconds: null));
    }

    [Fact]
    public void Demo_fault_retry_delay_override_is_ignored_when_faults_are_disabled()
    {
        Assert.Equal(
            TimeSpan.FromMilliseconds(50),
            DevelopmentDemoFaultRetryPolicy.ResolveFirstRetryDelay(enabled: false, configuredMilliseconds: 30_000));
    }

    [Fact]
    public void Demo_fault_retry_delay_can_be_extended_only_for_the_enabled_demo()
    {
        Assert.Equal(
            TimeSpan.FromSeconds(30),
            DevelopmentDemoFaultRetryPolicy.ResolveFirstRetryDelay(enabled: true, configuredMilliseconds: 30_000));
    }

    [Theory]
    [InlineData(49)]
    [InlineData(60_001)]
    public void Demo_fault_retry_delay_override_is_bounded(int milliseconds)
    {
        Assert.Throws<InvalidOperationException>(
            () => DevelopmentDemoFaultRetryPolicy.ResolveFirstRetryDelay(enabled: true, milliseconds));
    }
}
