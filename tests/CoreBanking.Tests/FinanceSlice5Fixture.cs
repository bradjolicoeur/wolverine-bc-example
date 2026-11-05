extern alias FinanceService;
extern alias AccrualsService;
using System.ComponentModel;
using System.Diagnostics;
using Alba;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wolverine;
using Xunit;
using FinanceProgram = FinanceService::Program;
using AccrualsProgram = AccrualsService::Program;
namespace CoreBanking.Tests;

public sealed class FinanceSlice5Fixture : IAsyncLifetime
{
    public IAlbaHost Host { get; private set; } = null!;
    public IAlbaHost Accruals { get; private set; } = null!;
    public IDocumentStore Store => Host.DocumentStore();
    public string Schema { get; } = $"finance_slice5_{Guid.NewGuid():N}";
    private string _containerTool = "";
    private readonly string _container = $"finance-slice5-{Guid.NewGuid():N}";
    private int _port;
    private bool _containerStarted;
    public Action<IServiceCollection>? ConfigureFinanceServices { get; set; }
    public string Connection(string database) => $"Host=localhost;Port={_port};Database={database};Username=postgres";

    public async ValueTask InitializeAsync()
    {
        foreach (var tool in new[] { "docker", "podman" })
        {
            try
            {
                await ContainerCommandAsync(tool, "version", "--format", "{{.Server.Version}}");
                _containerTool = tool;
                break;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException) { }
        }
        if (_containerTool.Length == 0) throw new InvalidOperationException("Finance isolated database tests require Docker or Podman.");
        try
        {
            await ContainerCommandAsync(_containerTool, "run", "--rm", "-d", "--name", _container,
                "-e", "POSTGRES_HOST_AUTH_METHOD=trust", "-p", "127.0.0.1::5432", "docker.io/library/postgres:18.3");
            _containerStarted = true;
            var address = await ContainerCommandAsync(_containerTool, "port", _container, "5432");
            _port = int.Parse(address.Trim().Split(':').Last(), System.Globalization.CultureInfo.InvariantCulture);
            var ready = false;
            for (var attempt = 0; attempt < 100 && !ready; attempt++)
            {
                try
                {
                    await using var connection = new NpgsqlConnection(Connection("postgres"));
                    await connection.OpenAsync();
                    foreach (var database in new[] { "finance-demobank", "finance-harborcu", "finance-master", "accruals-demobank", "accruals-harborcu", "accruals-master" })
                    {
                        await using var command = new NpgsqlCommand($"create database \"{database}\"", connection);
                        await command.ExecuteNonQueryAsync();
                    }
                    ready = true;
                }
                catch (NpgsqlException) { await Task.Delay(100); }
            }
            if (!ready) throw new InvalidOperationException("Isolated Finance PostgreSQL did not become ready.");
            Host = await StartHostAsync<FinanceProgram>("finance");
            Accruals = await StartHostAsync<AccrualsProgram>("accruals");
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task<IAlbaHost> StartHostAsync<T>(string context, string environment = "Development",
        string? schema = null, Action<IServiceCollection>? configure = null) where T : class
    {
        var config = new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{context}-master"] = Connection($"{context}-master"),
            [$"ConnectionStrings:{context}-demobank"] = Connection($"{context}-demobank"),
            [$"ConnectionStrings:{context}-harborcu"] = Connection($"{context}-harborcu"),
            ["ConnectionStrings:rabbitmq"] = "amqp://localhost:5672",
            ["ServiceProvenance:BrokerUserId"] = $"{context}-service",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = ""
        };
        if (environment != "Development") config["DemoFaults:Enabled"] = "true";
        for (var index = 0; index < BankTenantRegistry.DevelopmentBanks.Count; index++)
        {
            var bank = BankTenantRegistry.DevelopmentBanks[index];
            config[$"BankTenants:{index}:TenantId"] = bank.TenantId;
            config[$"BankTenants:{index}:Realm"] = bank.Realm;
            config[$"BankTenants:{index}:Issuer"] = bank.Issuer;
            config[$"BankTenants:{index}:AccountsConnectionName"] = bank.AccountsConnectionName;
            config[$"BankTenants:{index}:FinanceConnectionName"] = bank.FinanceConnectionName;
            config[$"BankTenants:{index}:ServiceClientId"] = bank.ServiceClientId;
        }
        var host = await AlbaHost.For<T>(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                    (d.ImplementationType?.Name == "BankRealmReadiness" ||
                     d.ImplementationType?.Name.Contains("Daemon", StringComparison.Ordinal) == true)).ToArray())
                    services.Remove(descriptor);
                services.ConfigureMarten(options => options.DatabaseSchemaName = schema ?? Schema);
                services.ConfigureWolverine(options =>
                {
                    options.ApplicationAssembly = typeof(T).Assembly;
                    options.Durability.MessageStorageSchemaName = schema ?? Schema;
                });
                services.DisableAllExternalWolverineTransports();
                services.RunWolverineInSoloMode();
                services.Configure<PolicySchemeOptions>(BankAuthentication.Scheme, options =>
                    options.ForwardDefaultSelector = _ => "slice5");
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "slice5";
                    options.DefaultChallengeScheme = "slice5";
                    options.DefaultForbidScheme = "slice5";
                }).AddScheme<AuthenticationSchemeOptions, ProductSlice3Authentication>("slice5", _ => { });
                (configure ?? (context == "finance" ? ConfigureFinanceServices : null))?.Invoke(services);
            });
        }, ConfigurationOverride.Create(config));
        foreach (var service in host.Services.GetServices<IHostedService>())
        {
            if (service.GetType().Name.Contains("Projection", StringComparison.Ordinal) ||
                service.GetType().Name.Contains("Daemon", StringComparison.Ordinal))
                await service.StopAsync(CancellationToken.None);
        }
        return host;
    }

    public async Task RestartFinanceAsync()
    {
        await Host.DisposeAsync();
        Host = await StartHostAsync<FinanceProgram>("finance");
    }

    public async Task RestartAccrualsAsync()
    {
        await Accruals.DisposeAsync();
        Accruals = await StartHostAsync<AccrualsProgram>("accruals");
    }

    public async ValueTask DisposeAsync()
    {
        try { if (Accruals is not null) await Accruals.DisposeAsync(); if (Host is not null) await Host.DisposeAsync(); }
        finally
        {
            if (_containerStarted)
            {
                await ContainerCommandAsync(_containerTool, "stop", "--time", "1", _container);
                _containerStarted = false;
            }
        }
    }

    private static async Task<string> ContainerCommandAsync(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start container runtime.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await error;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Container runtime operation {arguments[0]} failed.");
        return await output;
    }

}
