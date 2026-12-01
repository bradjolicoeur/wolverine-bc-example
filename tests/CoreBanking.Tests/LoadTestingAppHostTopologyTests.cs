using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Xunit;

namespace CoreBanking.Tests;

// Constructs the real AppHost topology without starting AppHost or banking resources.
public sealed class LoadTestingAppHostTopologyTests
{
    private static readonly string[] LoadTestResources =
        ["loadtest-otel-collector", "loadtest-prometheus", "loadtest-grafana", "dframe-controller",
            "loadtest-tokens", "loadtest-seed", "dframe-worker-1"];

    [Fact]
    public async Task EnabledTopologyRegistersHealthChecksAgainstDeclaredEndpoints()
    {
        await using var appHost = await CreateAsync("true");

        foreach (var name in LoadTestResources)
            Assert.Contains(appHost.Resources, resource => resource.Name == name);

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
    }

    [Fact]
    public async Task EveryWorkerReceivesItsSlotAndTotalCountForAccountPartitioning()
    {
        await using var appHost = await CreateAsync("true", 4);
        await using var services = appHost.Services.BuildServiceProvider();
        var context = new DistributedApplicationExecutionContext(
            new DistributedApplicationExecutionContextOptions(DistributedApplicationOperation.Run) { Services = services });
        foreach (var resource in appHost.Resources.Where(resource =>
                     resource.Name is "accounts-api" or "finance-service" or "dframe-controller"))
            foreach (var endpoint in resource.Annotations.OfType<EndpointAnnotation>())
                endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", endpoint.Port!.Value);

        for (var slot = 1; slot <= 4; slot++)
        {
            var worker = Assert.Single(appHost.Resources, resource => resource.Name == $"dframe-worker-{slot}");
            var environment = await EnvironmentAsync(worker, context, TestContext.Current.CancellationToken);
            Assert.Equal(slot.ToString(System.Globalization.CultureInfo.InvariantCulture), environment["LoadTesting__WorkerSlot"]);
            Assert.Equal("4", environment["LoadTesting__WorkerCount"]);
        }
    }

    [Fact]
    public async Task DisabledTopologyOmitsLoadTestingResources()
    {
        await using var appHost = await CreateAsync("false");

        Assert.DoesNotContain(appHost.Resources, resource =>
            LoadTestResources.Contains(resource.Name) || resource.Name.StartsWith("dframe-worker-", StringComparison.Ordinal));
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

    [Fact]
    public async Task ControllerOwnsItsListenersAndWorkerRegistersOverHttp2()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var appHost = await CreateAsync("true");
        await using var services = appHost.Services.BuildServiceProvider();
        var executionContext = new DistributedApplicationExecutionContext(
            new DistributedApplicationExecutionContextOptions(DistributedApplicationOperation.Run) { Services = services });
        var controller = Assert.IsType<ProjectResource>(
            Assert.Single(appHost.Resources, resource => resource.Name == "dframe-controller"));
        var endpoints = controller.Annotations.OfType<EndpointAnnotation>().ToArray();
        Assert.Equal(2, endpoints.Length);
        foreach (var endpoint in endpoints)
        {
            Assert.False(endpoint.IsProxied);
            Assert.Equal(endpoint.Port, endpoint.TargetPort);
            Assert.Equal("http", endpoint.UriScheme);
            endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", endpoint.Port!.Value);
        }
        var environment = await EnvironmentAsync(controller, executionContext, cancellationToken);
        foreach (var (name, port, protocol) in new[] { ("Http", 7312, "Http1"), ("Grpc", 7313, "Http2") })
        {
            Assert.Equal($"http://localhost:{port}", environment[$"Kestrel__Endpoints__{name}__Url"]);
            Assert.Equal(protocol, environment[$"Kestrel__Endpoints__{name}__Protocols"]);
        }
        Assert.Equal("demobank", environment["LoadTesting__Tenant"]);
        Assert.StartsWith("launch-", environment["LoadTesting__SeedSet"]);
        var worker = Assert.IsType<ProjectResource>(
            Assert.Single(appHost.Resources, resource => resource.Name == "dframe-worker-1"));
        foreach (var resource in appHost.Resources.Where(resource => resource.Name is "accounts-api" or "finance-service"))
            foreach (var endpoint in resource.Annotations.OfType<EndpointAnnotation>())
                endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", endpoint.Port!.Value);
        var workerEnvironment = await EnvironmentAsync(worker, executionContext, cancellationToken);
        Assert.Equal("http://localhost:7313", workerEnvironment["DFrame__ControllerAddress"]);
        Assert.Equal(environment["LoadTesting__TokenFilePath"], workerEnvironment["LoadTesting__TokenFilePath"]);
        Assert.DoesNotContain("LOADTEST_TELLER_PASSWORD", workerEnvironment.Keys);
        Assert.DoesNotContain("LOADTEST_OPERATIONS_PASSWORD", workerEnvironment.Keys);

        // Remap only the isolated test listeners; never start the AppHost or banking resources.
        using var httpReservation = new TcpListener(IPAddress.Loopback, 0);
        using var grpcReservation = new TcpListener(IPAddress.Loopback, 0);
        httpReservation.Start();
        grpcReservation.Start();
        var http = $"http://localhost:{((IPEndPoint)httpReservation.LocalEndpoint).Port}";
        var grpc = $"http://localhost:{((IPEndPoint)grpcReservation.LocalEndpoint).Port}";
        var root = SeedProgram.SourceRoot();
        var artifacts = Path.Combine(root, "artifacts", "load-tests", "controller-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(artifacts);
        environment["Kestrel__Endpoints__Http__Url"] = http;
        environment["Kestrel__Endpoints__Grpc__Url"] = grpc;
        environment["ASPNETCORE_URLS"] = http;
        environment["LoadTesting__RepositoryRoot"] = Path.Combine(artifacts, "repository");
        environment["LoadTesting__TokenFilePath"] = Path.Combine(artifacts, "absent-tokens.json");
        environment.Remove("LOADTEST_TELLER_PASSWORD");
        environment.Remove("LOADTEST_OPERATIONS_PASSWORD");
        // Delay exports past the bounded probe; the dashboard stand-in is unreachable.
        environment["LoadTesting__OtlpEndpoint"] = "http://127.0.0.1:14317";
        environment["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.2:24317";
        environment["OTEL_BSP_SCHEDULE_DELAY"] = "600000";
        environment["OTEL_METRIC_EXPORT_INTERVAL"] = "600000";
        environment["HOME"] = artifacts;
        environment["DOTNET_CLI_HOME"] = artifacts;
        Process? controllerProcess = null, workerProcess = null;
        Task<string>? controllerOutput = null, controllerError = null, workerOutput = null, workerError = null;
        try
        {
            httpReservation.Stop();
            grpcReservation.Stop();
            controllerProcess = StartProject("CoreBanking.LoadTests.Controller", environment);
            controllerOutput = controllerProcess.StandardOutput.ReadToEndAsync(CancellationToken.None);
            controllerError = controllerProcess.StandardError.ReadToEndAsync(CancellationToken.None);
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
                { Timeout = TimeSpan.FromSeconds(2) };
            await WaitFor(async () =>
            {
                using var response = await client.GetAsync(http, cancellationToken);
                return response.StatusCode == HttpStatusCode.OK;
            }, controllerProcess, cancellationToken);
            var launchUrl = http + "/launch";
            var launchHtml = await client.GetStringAsync(launchUrl, cancellationToken);
            Assert.Contains("Start bounded run", launchHtml);
            using (var crossOrigin = new HttpRequestMessage(HttpMethod.Post, launchUrl))
            {
                crossOrigin.Headers.Add("Origin", "http://127.0.0.1:99");
                using var response = await client.SendAsync(crossOrigin, cancellationToken);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }
            using (var missingCsrf = new HttpRequestMessage(HttpMethod.Post, launchUrl)
                   { Content = new FormUrlEncodedContent([new("workload", "eod")]) })
            {
                missingCsrf.Headers.Add("Origin", http);
                using var response = await client.SendAsync(missingCsrf, cancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            string Field(string name) =>
                WebUtility.HtmlDecode(Regex.Match(launchHtml, $"name=\"{name}\" value=\"([^\"]+)\"").Groups[1].Value);
            HttpRequestMessage LaunchEod()
            {
                var request = new HttpRequestMessage(HttpMethod.Post, launchUrl)
                {
                    Content = new FormUrlEncodedContent([new("__RequestVerificationToken", Field("__RequestVerificationToken")),
                        new("ticket", Field("ticket")), new("workload", "eod"), new("requests", "1"),
                        new("concurrency", "1"), new("workers", "1")])
                };
                request.Headers.Add("Origin", http);
                return request;
            }
            using (var notReady = LaunchEod())
            {
                using var response = await client.SendAsync(notReady, cancellationToken);
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                Assert.Contains("workers are not ready", await response.Content.ReadAsStringAsync(cancellationToken));
            }
            using var h2 = new HttpRequestMessage(HttpMethod.Get, grpc)
                { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            using var h2Response = await client.SendAsync(h2, cancellationToken);
            Assert.Equal(HttpVersion.Version20, h2Response.Version);

            workerEnvironment["DFrame__ControllerAddress"] = grpc;
            workerEnvironment["LoadTesting__TokenFilePath"] = Path.Combine(artifacts, "absent-tokens.json");
            workerEnvironment["LoadTesting__ArtifactDirectory"] = artifacts;
            workerEnvironment["LoadTesting__OtlpEndpoint"] = "http://127.0.0.1:14317";
            workerEnvironment["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.2:24317";
            workerEnvironment["OTEL_BSP_SCHEDULE_DELAY"] = "600000";
            workerEnvironment["OTEL_METRIC_EXPORT_INTERVAL"] = "600000";
            workerEnvironment["HOME"] = artifacts;
            workerEnvironment["DOTNET_CLI_HOME"] = artifacts;
            workerProcess = StartProject("CoreBanking.LoadTests.Worker", workerEnvironment);
            workerOutput = workerProcess.StandardOutput.ReadToEndAsync(CancellationToken.None);
            workerError = workerProcess.StandardError.ReadToEndAsync(CancellationToken.None);
            await WaitFor(async () =>
            {
                var html = await client.GetStringAsync(launchUrl, cancellationToken);
                return html.Contains("1 connected worker(s) · Idle", StringComparison.Ordinal);
            }, workerProcess, cancellationToken);
            // The test child has no token file or credentials, so preflight cannot contact Keycloak.
            using (var preflight = LaunchEod())
            {
                using var response = await client.SendAsync(preflight, cancellationToken);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Contains("Token preflight failed. No run started.", await response.Content.ReadAsStringAsync(cancellationToken));
            }
            Assert.Empty(Directory.GetFiles(artifacts, "*.jsonl", SearchOption.AllDirectories));
            Assert.False(File.Exists(workerEnvironment["LoadTesting__TokenFilePath"]));
        }
        catch (Exception error)
        {
            await Stop(workerProcess);
            await Stop(controllerProcess);
            Assert.Fail($"{error}\nController:\n{(controllerOutput is null ? "" : await controllerOutput)}" +
                $"\n{(controllerError is null ? "" : await controllerError)}\nWorker:\n" +
                $"{(workerOutput is null ? "" : await workerOutput)}\n{(workerError is null ? "" : await workerError)}");
        }
        finally
        {
            await Stop(workerProcess);
            await Stop(controllerProcess);
            workerProcess?.Dispose();
            controllerProcess?.Dispose();
            Directory.Delete(artifacts, recursive: true);
        }
    }

    static async Task<Dictionary<string, string>> EnvironmentAsync(
        IResource resource, DistributedApplicationExecutionContext context, CancellationToken cancellationToken)
    {
        var configuration = await ExecutionConfigurationBuilder.Create(resource)
            .WithEnvironmentVariablesConfig().BuildAsync(context, cancellationToken: cancellationToken);
        Assert.Null(configuration.Exception);
        return configuration.EnvironmentVariables.ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    static Process StartProject(string project, IDictionary<string, string> environment)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.Combine(SeedProgram.SourceRoot(), "tests", project),
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Do not inherit machine telemetry headers or launcher configuration into isolated probes.
        foreach (var key in start.Environment.Keys.Where(key =>
                     key.StartsWith("OTEL_") || key.StartsWith("ASPNETCORE_") ||
                     key.StartsWith("Kestrel__") || key.StartsWith("LoadTesting__") ||
                     key.StartsWith("LOADTEST_")).ToArray())
            start.Environment.Remove(key);
        foreach (var (key, value) in environment)
            start.Environment[key] = value;
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory);
        start.ArgumentList.Add(Path.Combine("bin", testOutput.Parent!.Name, testOutput.Name, project + ".dll"));
        return Process.Start(start)!;
    }

    static async Task WaitFor(Func<Task<bool>> condition, Process process, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        while (!timeout.IsCancellationRequested)
        {
            Assert.False(process.HasExited, "The isolated process exited before readiness.");
            try { if (await condition()) return; }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            await Task.Delay(100, timeout.Token);
        }
        Assert.Fail("Isolated process readiness timed out.");
    }

    static async Task Stop(Process? process)
    {
        if (process is null || process.HasExited) return;
        process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync(CancellationToken.None);
    }

    private static Task<IDistributedApplicationTestingBuilder> CreateAsync(string loadTestingEnabled, int workerCount = 1) =>
        DistributedApplicationTestingBuilder.CreateAsync<Projects.CoreBanking_AppHost>(
            [$"LoadTesting:Enabled={loadTestingEnabled}", $"LoadTesting:WorkerCount={workerCount}", "PortalHistory:Enabled=false",
                "Parameters:loadtest-teller-password=synthetic-test-teller", "Parameters:loadtest-operations-password=synthetic-test-ops"],
            (options, settings) => settings.EnvironmentName = "Development");
}
