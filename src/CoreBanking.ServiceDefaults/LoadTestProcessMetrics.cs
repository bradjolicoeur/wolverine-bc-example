using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;

namespace CoreBanking.ServiceDefaults;

public sealed class LoadTestProcessMetrics : IHostedService, IDisposable
{
    public const string MeterName = "CoreBanking.LoadTests";

    private readonly Process _process = Process.GetCurrentProcess();
    private readonly Meter _meter = new(MeterName);
    private readonly ObservableCounter<double> _cpuTime;
    private readonly ObservableGauge<long> _workingSet;

    public LoadTestProcessMetrics()
    {
        _cpuTime = _meter.CreateObservableCounter(
            "loadtest.process.cpu.time",
            () =>
            {
                _process.Refresh();
                return _process.TotalProcessorTime.TotalSeconds;
            },
            "s");
        _workingSet = _meter.CreateObservableGauge(
            "loadtest.process.memory",
            () =>
            {
                _process.Refresh();
                return _process.WorkingSet64;
            },
            "By");
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose()
    {
        _meter.Dispose();
        _process.Dispose();
    }
}
