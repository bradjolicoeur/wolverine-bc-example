using Alba;
using CoreBanking.ServiceDefaults;
using Marten;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wolverine;
using Wolverine.Marten;

namespace CoreBanking.Tests;

internal static class ProductionHttpFixtureSupport
{
    public static async Task<IAlbaHost> StartAsync<TProgram>(
        AspireFixture fixture,
        string context,
        string schema,
        IDictionary<string, string> connections)
        where TProgram : class
    {
        var configuration = new Dictionary<string, string?>
        {
            ["ServiceProvenance:BrokerUserId"] = $"{context}-service",
            ["ConnectionStrings:rabbitmq"] = await fixture.GetConnectionStringAsync($"rabbitmq-{context}"),
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = ""
        };
        foreach (var suffix in new[] { "master", "demobank", "harborcu" })
        {
            var name = $"{context}-{suffix}";
            var connection = await fixture.GetConnectionStringAsync(name)
                ?? throw new InvalidOperationException("Missing fixture database resource.");
            connections.Add(name, connection);
            configuration[$"ConnectionStrings:{name}"] = connection;
        }

        for (var index = 0; index < BankTenantRegistry.DevelopmentBanks.Count; index++)
        {
            var bank = BankTenantRegistry.DevelopmentBanks[index];
            configuration[$"BankTenants:{index}:TenantId"] = bank.TenantId;
            configuration[$"BankTenants:{index}:Realm"] = bank.Realm;
            configuration[$"BankTenants:{index}:Issuer"] = bank.Issuer;
            configuration[$"BankTenants:{index}:AccountsConnectionName"] = bank.AccountsConnectionName;
            configuration[$"BankTenants:{index}:FinanceConnectionName"] = bank.FinanceConnectionName;
            configuration[$"BankTenants:{index}:ServiceClientId"] = bank.ServiceClientId;
        }

        return await AlbaHost.For<TProgram>(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                services.ConfigureMarten(options => options.DatabaseSchemaName = schema);
                services.ConfigureWolverine(options =>
                {
                    options.ApplicationAssembly = typeof(TProgram).Assembly;
                    options.Durability.MessageStorageSchemaName = schema;
                });
                services.DisableAllExternalWolverineTransports();
                services.RunWolverineInSoloMode();
            });
        }, ConfigurationOverride.Create(configuration));
    }
}
