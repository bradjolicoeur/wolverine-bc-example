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
        options.Schema.For<EligibleParty>();
        options.Schema.For<AvailableProduct>().UseOptimisticConcurrency(true);
        options.Schema.For<AccountTransactionIdempotencyRecord>();
        options.Schema.For<AccountLifecycleIdempotencyRecord>();
        options.Schema.For<AccountAccrualIdempotencyRecord>();
        options.Schema.For<AccountBalanceReadModel>();
        options.Events.AddEventType<AccountOpened>();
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
    }
}
