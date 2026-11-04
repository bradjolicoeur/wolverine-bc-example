using CoreBanking.Products.Service.Domain;
using CoreBanking.Products.Service.Features;
using CoreBanking.ServiceDefaults;
using JasperFx.Resources;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
using Marten;
using Wolverine.Marten;

namespace CoreBanking.Products.Service.Persistence;

public static class MartenConfiguration
{
    public static void AddProductsPersistence(this WebApplicationBuilder builder, BankTenantRegistry tenants)
    {
        var databases = new TenantDatabaseRegistry(builder.Configuration, tenants, BankContext.Products);
        var master = TenantDatabaseRegistry.RequireConnection(builder.Configuration, "products-master");
        builder.Services.AddSingleton(databases);
        builder.Services.AddMarten(options => Configure(options, databases))
            .ApplyAllDatabaseChangesOnStartup()
            .AddAsyncDaemon(DaemonMode.Solo)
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
        options.Schema.For<ProductVersionDocument>();
        options.Projections.Snapshot<DepositProduct>(SnapshotLifecycle.Async);
        options.Schema.For<ProductDraftIdempotency>();
        options.Schema.For<ProductCodeReservation>();
        options.Schema.For<DepositProduct>().Index(x => x.SearchName);
        options.Schema.For<DepositProduct>().Index(x => x.FriendlyCode);
        options.Schema.For<DepositProduct>().Index(x => x.Retired);
        options.Events.AddEventType<ProductDisplayMetadataAssigned>();
        options.Events.AddEventType<ProductDrafted>();
        options.Events.AddEventType<ProductTermsDefined>();
        options.Events.AddEventType<ProductVersionPublished>();
        options.Events.AddEventType<ProductRetired>();
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
    }
}
