using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace CoreBanking.LoadTests.Worker;

public sealed class LoadTestTelemetryHostedService(
    MeterProvider meterProvider,
    TracerProvider tracerProvider,
    LoadTestMetrics metrics) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = meterProvider;
        _ = tracerProvider;
        _ = metrics;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
