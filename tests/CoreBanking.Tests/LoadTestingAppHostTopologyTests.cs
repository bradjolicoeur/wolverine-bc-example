using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoreBanking.Tests;

public sealed class LoadTestingAppHostTopologyTests
{
    private static readonly string[] LoadTestResources =
        ["loadtest-otel-collector", "loadtest-prometheus", "loadtest-grafana",
            "loadtest-controller", "loadtest-tokens", "loadtest-seed", "loadtest-k6"];

    [Fact]
    public async Task EnabledTopologyAddsK6AfterPreparationAndObservabilityResources()
    {
        await using var appHost = await CreateAsync("true");

        foreach (var name in LoadTestResources)
            Assert.Contains(appHost.Resources, resource => resource.Name == name);
        Assert.DoesNotContain(appHost.Resources, resource =>
            resource.Name.Contains("dframe", StringComparison.OrdinalIgnoreCase) ||
            resource.Name.StartsWith("dframe-worker-", StringComparison.Ordinal));

        var registrations = appHost.Services.BuildServiceProvider()
            .GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Select(registration => registration.Name).ToHashSet();
        foreach (var (name, endpoint) in new[]
                 {
                     ("loadtest-otel-collector", "health"), ("loadtest-prometheus", "http"),
                     ("loadtest-grafana", "http")
                 })
        {
            var resource = Assert.Single(appHost.Resources, resource => resource.Name == name);
            Assert.Contains(resource.Annotations.OfType<EndpointAnnotation>(), annotation => annotation.Name == endpoint);
            var healthCheck = Assert.Single(resource.Annotations.OfType<HealthCheckAnnotation>());
            Assert.Contains(healthCheck.Key, registrations);
        }

        var launcher = Assert.IsType<ProjectResource>(
            Assert.Single(appHost.Resources, resource => resource.Name == "loadtest-controller"));
        var launchEndpoint = Assert.Single(launcher.Annotations.OfType<EndpointAnnotation>(),
            endpoint => endpoint.Name == "http");
        Assert.Equal("http", launchEndpoint.Name);
        Assert.Equal(7312, launchEndpoint.Port);
        Assert.False(launchEndpoint.IsProxied);
        var controlEndpoint = Assert.Single(launcher.Annotations.OfType<EndpointAnnotation>(),
            endpoint => endpoint.Name == "control");
        Assert.Equal(7313, controlEndpoint.Port);
        Assert.Equal(7312, controlEndpoint.TargetPort);
        Assert.True(controlEndpoint.IsProxied);

        var k6 = Assert.Single(appHost.Resources, resource => resource.Name == "loadtest-k6");
        var dashboard = Assert.Single(k6.Annotations.OfType<EndpointAnnotation>(),
            endpoint => endpoint.Name == "dashboard");
        Assert.Equal("dashboard", dashboard.Name);
        Assert.Equal(5665, dashboard.Port);
    }

    [Fact]
    public async Task DisabledTopologyOmitsK6PreparationAndMetricsResources()
    {
        await using var appHost = await CreateAsync("false");

        Assert.DoesNotContain(appHost.Resources, resource => LoadTestResources.Contains(resource.Name));
        Assert.DoesNotContain(appHost.Resources, resource =>
            resource.Name.Contains("dframe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DemoActivityIsAbsentByDefaultAndRequiresHistoricalFixture()
    {
        await using var appHost = await CreateAsync("false");
        Assert.DoesNotContain(appHost.Resources, resource => resource.Name == "demo-activity");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var invalid = await DistributedApplicationTestingBuilder.CreateAsync<Projects.CoreBanking_AppHost>(
                ["DemoActivity:Enabled=true", "PortalHistory:Enabled=false"],
                (options, settings) => settings.EnvironmentName = "Development",
                TestContext.Current.CancellationToken);
        });
    }

    [Fact]
    public async Task DemoActivityIsRegisteredOnlyForEnabledDevelopmentFixture()
    {
        await using var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.CoreBanking_AppHost>(
            ["DemoActivity:Enabled=true", "PortalHistory:Enabled=true"],
            (options, settings) => settings.EnvironmentName = "Development",
            TestContext.Current.CancellationToken);
        Assert.Contains(appHost.Resources, resource => resource.Name == "demo-activity");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var invalid = await DistributedApplicationTestingBuilder.CreateAsync<Projects.CoreBanking_AppHost>(
                ["DemoActivity:Enabled=true", "PortalHistory:Enabled=true"],
                (options, settings) => settings.EnvironmentName = "Production",
                TestContext.Current.CancellationToken);
        });
    }

    private static Task<IDistributedApplicationTestingBuilder> CreateAsync(string loadTestingEnabled) =>
        DistributedApplicationTestingBuilder.CreateAsync<Projects.CoreBanking_AppHost>(
            [$"LoadTesting:Enabled={loadTestingEnabled}", "PortalHistory:Enabled=false",
                "Parameters:loadtest-teller-password=synthetic-test-teller",
                "Parameters:loadtest-operations-password=synthetic-test-ops"],
            (options, settings) => settings.EnvironmentName = "Development");
}
