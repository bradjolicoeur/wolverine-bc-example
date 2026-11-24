using CoreBanking.LoadTests.Worker;
using DFrame;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using OpenTelemetry.Resources;
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using CoreBanking.ServiceDefaults;

var host = Host.CreateDefaultBuilder(args);
host.ConfigureServices((context, services) =>
{
    var options = LoadTestingOptions.FromConfiguration(
        context.Configuration, context.HostingEnvironment.EnvironmentName);
    services.AddSingleton(options);
    services.AddSingleton<ILoadTestTokenSource, LoadTestTokenSource>();
    services.AddSingleton<LoadTestProcessMetrics>();
    services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<LoadTestProcessMetrics>());
    services.AddSingleton<LoadTestMetrics>();
    services.AddSingleton<LoadTestLedger>();
    services.AddSingleton<ILoadTestLedger>(serviceProvider => serviceProvider.GetRequiredService<LoadTestLedger>());
    services.AddSingleton<LoadTestClients>();
    services.AddSingleton<LoadTestScenarioRunner>();

    var resource = ResourceBuilder.CreateDefault()
        .AddService($"dframe-worker-{options.WorkerSlot}")
        .AddAttributes(
    [
        new KeyValuePair<string, object>("service.namespace", "corebanking"),
        new KeyValuePair<string, object>("component_role", "generator"),
        new KeyValuePair<string, object>("worker_slot", options.WorkerSlot.ToString())
    ]);
    services.AddSingleton<MeterProvider>(_ =>
    {
        var metrics = Sdk.CreateMeterProviderBuilder()
        .SetResourceBuilder(resource)
        .AddMeter("CoreBanking.LoadTests")
        .AddRuntimeInstrumentation()
        .AddHttpClientInstrumentation()
        .AddView("loadtest.http.duration", new ExplicitBucketHistogramConfiguration
        {
            Boundaries = [0.001, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60]
        })
        .AddView("loadtest.business.duration", new ExplicitBucketHistogramConfiguration
        {
            Boundaries = [0.01, 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60, 120, 300]
        })
        .AddView("loadtest.observer.duration", new ExplicitBucketHistogramConfiguration
        {
            Boundaries = [0.001, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60]
        })
        .AddOtlpExporter("load-testing", exporter =>
        {
            exporter.Endpoint = options.OtlpEndpoint;
            exporter.Protocol = OtlpExportProtocol.Grpc;
        });
        if (!string.IsNullOrWhiteSpace(context.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            metrics.AddOtlpExporter();
        return metrics.Build();
    });
    services.AddSingleton<TracerProvider>(_ => Sdk.CreateTracerProviderBuilder()
        .SetResourceBuilder(resource)
        .AddSource(LoadTestScenarioRunner.ActivitySourceName)
        .AddHttpClientInstrumentation()
        .AddOtlpExporter()
        .Build());
    services.AddHostedService<LoadTestTelemetryHostedService>();
});

await host.RunDFrameWorkerAsync((context, options) =>
{
    options.ControllerAddress = context.Configuration["DFrame:ControllerAddress"]
        ?? throw new InvalidOperationException("DFrame:ControllerAddress must be configured by the local AppHost.");
    options.VirtualProcess = 1;
    // Keep progress visible on small runs without sending a gRPC update for every success.
    options.BatchRate = 5;
    options.Metadata = new Dictionary<string, string>
    {
        ["component_role"] = "generator",
        ["worker_slot"] = context.Configuration["LoadTesting:WorkerSlot"] ?? "unknown"
    };
    options.WorkloadAssemblies = [typeof(DepositToFinanceWorkload).Assembly];
});
