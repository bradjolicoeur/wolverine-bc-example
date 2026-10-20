using CoreBanking.ServiceDefaults;
using JasperFx.Resources;
using Marten;
using Wolverine.Marten;

namespace CoreBanking.Accounts.Api.Persistence;

public static class MartenConfiguration
{
    public static void AddAccountsPersistence(this WebApplicationBuilder builder, BankTenantRegistry tenants)
    {
        var databases = new TenantDatabaseRegistry(builder.Configuration, tenants, BankContext.Accounts);
        var master = TenantDatabaseRegistry.RequireConnection(builder.Configuration, "accounts-master");
        builder.Services.AddSingleton(databases);
        builder.Services.AddMarten(options => Configure(options, databases))
            .ApplyAllDatabaseChangesOnStartup()
            .IntegrateWithWolverine(options => options.MainDatabaseConnectionString = master);
        builder.Services.AddResourceSetupOnStartup();
    }

    public static void Configure(StoreOptions options, TenantDatabaseRegistry databases)
    {
        options.MultiTenantedDatabases(mapping =>
        {
            foreach (var database in databases.All)
                mapping.AddSingleTenantDatabase(database.ConnectionString, database.TenantId);
        });
        options.Schema.For<EligibleParty>();
        options.Schema.For<AvailableProduct>().UseOptimisticConcurrency(true);
        options.Events.AddEventType<AccountOpened>();
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
    }
}
