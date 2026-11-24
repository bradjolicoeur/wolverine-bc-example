using CoreBanking.ServiceDefaults;
using CoreBanking.Finance.Service.Persistence;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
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
        builder.Services.AddMarten(options => Configure(
                options, databases, builder.Configuration.GetValue("LoadTesting:Enabled", false)))
            .ApplyAllDatabaseChangesOnStartup()
            .AddAsyncDaemon(DaemonMode.Solo)
            .IntegrateWithWolverine(options => options.MainDatabaseConnectionString = master);
        builder.Services.AddResourceSetupOnStartup();
    }

    public static void Configure(
        StoreOptions options, TenantDatabaseRegistry databases, bool trackEventCounters = false)
    {
        if (trackEventCounters)
            options.OpenTelemetry.TrackEventCounters();

        options.Schema.For<CoreBanking.Processes.ProcessAdmissionReceipt>();
        options.MultiTenantedDatabases(mapping =>
        {
            foreach (var database in databases.All)
                mapping.AddSingleTenantDatabase(database.ConnectionString, database.TenantId);
        });
        options.Events.AddEventType<GLJournalPosted>();
        options.Events.AddEventType<EndOfDayRunStarted>();
        options.Events.AddEventType<AccountingPeriodClosedEvent>();
        options.Events.AddEventType<StatementRevisionIssuedEvent>();
        options.Schema.For<DailyAccrualCompletionReceipt>().UseOptimisticConcurrency(true);
        options.Schema.For<PeriodCapitalizationCompletionReceipt>().UseOptimisticConcurrency(true);
        options.Projections.Add<TrialBalanceProjection>(ProjectionLifecycle.Async);
        options.Schema.For<StatementReadModel>().Index(s => s.AccountId);
        options.Schema.For<StatementReadModel>().Index(s => new { s.PeriodEnd, s.PeriodStart });
        options.Projections.Add<StatementProjection>(ProjectionLifecycle.Async);
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
    }
}
