using CoreBanking.Party.Api.Domain;
using CoreBanking.Party.Api.Features;
using CoreBanking.ServiceDefaults;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
using JasperFx.Resources;
using Marten;
using Wolverine.Marten;

namespace CoreBanking.Party.Api.Persistence;

public static class MartenConfiguration
{
    public static void AddPartyPersistence(this WebApplicationBuilder builder, BankTenantRegistry tenants)
    {
        var databases = new TenantDatabaseRegistry(builder.Configuration, tenants, BankContext.Party);
        var master = TenantDatabaseRegistry.RequireConnection(builder.Configuration, "party-master");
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
        options.Schema.For<PartyRegistrationIdempotency>();
        options.Schema.For<PartyProfile>();
        options.Events.AddEventType<PartyRegistered>();
        options.Events.AddEventType<PartyScreened>();
        options.Events.AddEventType<OnboardingStarted>();
        options.Events.AddEventType<SyntheticKycCompleted>();
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
        options.Projections.Add<OnboardingStatusProjection>(ProjectionLifecycle.Async);
    }
}
