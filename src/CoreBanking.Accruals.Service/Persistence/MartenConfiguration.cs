using CoreBanking.ServiceDefaults;
using CoreBanking.Accruals.Service;
using JasperFx.Resources;
using Marten;
using Wolverine.Marten;

namespace CoreBanking.Accruals.Service.Persistence;

public static class MartenConfiguration
{
    public static void AddAccrualsPersistence(this WebApplicationBuilder builder, BankTenantRegistry tenants)
    {
        var databases = new TenantDatabaseRegistry(builder.Configuration, tenants, BankContext.Accruals);
        var master = TenantDatabaseRegistry.RequireConnection(builder.Configuration, "accruals-master");
        builder.Services.AddSingleton(databases);
        builder.Services.AddMarten(options => Configure(options, databases))
            .ApplyAllDatabaseChangesOnStartup()
            .IntegrateWithWolverine(options => options.MainDatabaseConnectionString = master);
        builder.Services.AddResourceSetupOnStartup();
    }

    public static void Configure(StoreOptions options, TenantDatabaseRegistry databases)
    {
        options.Schema.For<CoreBanking.Processes.ProcessAdmissionReceipt>();
        options.MultiTenantedDatabases(mapping =>
        {
            foreach (var database in databases.All)
                mapping.AddSingleTenantDatabase(database.ConnectionString, database.TenantId);
        });
        options.Schema.For<AccrualAccountSnapshot>().UseOptimisticConcurrency(true);
        options.Schema.For<AccrualDateRunLock>();
        options.Events.AddEventType<AccrualBatchStarted>();
        options.Events.AddEventType<AccrualCalculated>();
        options.Events.AddEventType<AccrualBatchCompleted>();
        options.Events.AddEventType<AccrualPostingAcknowledged>();
        options.Events.AddEventType<AccrualBatchPosted>();
        options.Events.AddEventType<DailyAccrualCompletionPublished>();
        options.Events.AddEventType<CapitalizationRequested>();
        options.Events.AddEventType<CapitalizationBatchStarted>();
        options.Events.AddEventType<CapitalizationRequestsCheckpointed>();
        options.Events.AddEventType<CapitalizationApplied>();
        options.Events.AddEventType<CapitalizationBatchApplied>();
        options.Events.AddEventType<PeriodCapitalizationCompletionPublished>();
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
    }
}
