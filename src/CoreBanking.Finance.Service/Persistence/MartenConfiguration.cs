using CoreBanking.ServiceDefaults;
using JasperFx.Resources;
using Marten;
using Wolverine.Marten;

namespace CoreBanking.Finance.Service.Persistence;

public static class MartenConfiguration
{
    public static void AddFinancePersistence(this WebApplicationBuilder builder, BankTenantRegistry tenants)
    {
        var databases = new TenantDatabaseRegistry(builder.Configuration, tenants, BankContext.Finance);
        var master = TenantDatabaseRegistry.RequireConnection(builder.Configuration, "finance-master");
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
        options.Events.AddEventType<GLJournalPosted>();
        options.Events.AddEventType<EndOfDayRunStarted>();
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
    }
}
