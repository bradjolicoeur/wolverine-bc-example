namespace CoreBanking.ServiceDefaults;

public sealed class DevelopmentFaultSwitch(bool enabled)
{
    private readonly object _sync = new();
    private bool _armed;
    private string? _target;
    private int _injectedCount;

    public bool Enabled { get; } = enabled;

    public static bool IsEnabled(string environmentName, bool configured) =>
        configured && string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase);

    public bool Arm(string? target = null)
    {
        if (!Enabled) return false;

        lock (_sync)
        {
            if (_armed) return false;
            _target = target;
            _armed = true;
            return true;
        }
    }

    public bool TryConsume(string? target = null)
    {
        if (!Enabled) return false;

        lock (_sync)
        {
            if (!_armed || (_target is not null && !string.Equals(_target, target, StringComparison.Ordinal)))
                return false;

            _armed = false;
            _target = null;
            _injectedCount++;
            return true;
        }
    }

    public DevelopmentFaultState State()
    {
        lock (_sync)
            return new DevelopmentFaultState(Enabled, _armed, _injectedCount);
    }
}

public sealed record DevelopmentFaultState(bool Enabled, bool Armed, int InjectedCount);

public sealed class DevelopmentDemoFaultException() : Exception("Development-only demo failure.");

public static class DevelopmentDemoFaultRetryPolicy
{
    private static readonly TimeSpan DefaultFirstRetryDelay = TimeSpan.FromMilliseconds(50);

    public static TimeSpan ResolveFirstRetryDelay(bool enabled, int? configuredMilliseconds)
    {
        if (!enabled || configuredMilliseconds is null)
            return DefaultFirstRetryDelay;

        if (configuredMilliseconds is < 50 or > 60_000)
            throw new InvalidOperationException(
                "The development demo fault retry delay must be between 50 and 60000 milliseconds.");

        return TimeSpan.FromMilliseconds(configuredMilliseconds.Value);
    }
}
