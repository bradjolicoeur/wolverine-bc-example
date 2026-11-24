using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using OpenTelemetry.Exporter;
using CoreBanking.ServiceDefaults;

namespace Microsoft.Extensions.Hosting;

public static class Extensions
{
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var loadTestingEnabled = builder.Environment.IsDevelopment() &&
            bool.TryParse(builder.Configuration["LoadTesting:Enabled"], out var enabled) && enabled;
        var aspireOtlpEnabled = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
            if (aspireOtlpEnabled)
                logging.AddOtlpExporter();
        });
        var telemetry = builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation().AddRuntimeInstrumentation();
                if (loadTestingEnabled)
                {
                    metrics.AddMeter("Wolverine*")
                        .AddMeter("Marten")
                        .AddMeter(LoadTestProcessMetrics.MeterName);
                }
            })
            .WithTracing(tracing =>
            {
                tracing.AddSource(builder.Environment.ApplicationName);
                if (loadTestingEnabled)
                    tracing.AddSource("Wolverine", "Marten");
                tracing
                .AddAspNetCoreInstrumentation(o => o.Filter = context =>
                    !context.Request.Path.StartsWithSegments("/health") &&
                    !context.Request.Path.StartsWithSegments("/alive"))
                .AddHttpClientInstrumentation();
            });
        if (loadTestingEnabled)
        {
            builder.Services.AddSingleton<LoadTestProcessMetrics>();
            builder.Services.AddHostedService(services => services.GetRequiredService<LoadTestProcessMetrics>());
            var metricsEndpoint = builder.Configuration["LoadTesting:OtlpEndpoint"];
            if (!Uri.TryCreate(metricsEndpoint, UriKind.Absolute, out var collectorEndpoint) ||
                collectorEndpoint.Scheme != Uri.UriSchemeHttp ||
                collectorEndpoint.Host is not ("localhost" or "127.0.0.1" or "::1") ||
                collectorEndpoint.Port != 14317)
                throw new InvalidOperationException("LoadTesting:OtlpEndpoint must be configured as a local HTTP OTLP collector URL.");

            telemetry.WithMetrics(metrics => metrics.AddOtlpExporter("load-testing", options =>
            {
                options.Endpoint = collectorEndpoint;
                options.Protocol = OtlpExportProtocol.Grpc;
            }));
        }
        if (aspireOtlpEnabled)
        {
            telemetry.WithMetrics(metrics => metrics.AddOtlpExporter())
                .WithTracing(tracing => tracing.AddOtlpExporter());
        }
        builder.Services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);
        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();
            http.AddServiceDiscovery();
        });
        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
        {
            app.MapHealthChecks("/health").AllowAnonymous();
            app.MapHealthChecks("/alive", new HealthCheckOptions
            {
                Predicate = check => check.Tags.Contains("live")
            }).AllowAnonymous();
        }
        return app;
    }
}
