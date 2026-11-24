using CoreBanking.ServiceDefaults;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Accounts.Contracts.V1;
using JasperFx.Resources;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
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
        builder.Services.AddMarten(options => Configure(
                options, databases, builder.Configuration.GetValue("LoadTesting:Enabled", false)))
            .ApplyAllDatabaseChangesOnStartup()
            .AddAsyncDaemon(DaemonMode.Solo)
            .IntegrateWithWolverine(options => options.MainDatabaseConnectionString = master);
        builder.Services.AddResourceSetupOnStartup();
        builder.Services.AddSingleton<AccountReferenceBackfillService>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<AccountReferenceBackfillService>());
    }

    public static void Configure(
        StoreOptions options, TenantDatabaseRegistry databases, bool trackEventCounters = false)
    {
        if (trackEventCounters)
            options.OpenTelemetry.TrackEventCounters();

        options.MultiTenantedDatabases(mapping =>
        {
            foreach (var database in databases.All)
                mapping.AddSingleTenantDatabase(database.ConnectionString, database.TenantId);
        });
        options.Schema.For<EligibleParty>();
        options.Schema.For<AvailableProduct>().UseOptimisticConcurrency(true);
        options.Schema.For<AccountTransactionIdempotencyRecord>();
        options.Schema.For<AccountLifecycleIdempotencyRecord>();
        options.Schema.For<AccountAccrualIdempotencyRecord>();
        options.Schema.For<AccountBalanceReadModel>();
        options.Schema.For<AccountReferenceAllocatorState>().UseOptimisticConcurrency(true);
        options.Schema.For<AccountReferenceReservation>().UniqueIndex(x => x.AccountId);
        options.Schema.For<ProductVersionDisplay>().UseOptimisticConcurrency(true);
        options.Schema.For<AccountDirectoryEntry>().Index(x => x.PartyId);
        options.Schema.For<AccountDirectoryEntry>().Index(x => x.AccountReference);
        options.Events.AddEventType<AccountOpened>();
        options.Events.AddEventType<AccountDisplayReferenceAssigned>();
        options.Events.AddEventType<AccountReferenceSequenceAdvanced>();
        options.Events.AddEventType<AccountDepositPosted>();
        options.Events.AddEventType<AccountWithdrawalPosted>();
        options.Events.AddEventType<AccountFundsHoldPlaced>();
        options.Events.AddEventType<AccountFundsHoldReleased>();
        options.Events.AddEventType<AccountFrozen>();
        options.Events.AddEventType<AccountUnfrozen>();
        options.Events.AddEventType<AccountMarkedDormant>();
        options.Events.AddEventType<AccountReactivated>();
        options.Events.AddEventType<AccountClosed>();
        options.Events.AddEventType<AccountAccrualPosted>();
        options.Events.AddEventType<AccountLifecycleChangedV1>();
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
        options.Projections.Add<AccountBalanceProjection>(ProjectionLifecycle.Async);
        options.Projections.Add<AccountDirectoryProjection>(ProjectionLifecycle.Inline);
    }
}
