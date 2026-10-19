using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using JasperFx.Resources;
using Marten;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.Marten;
using Wolverine.RabbitMQ;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
var authority = builder.Configuration["Identity:Authority"]
    ?? (builder.Environment.IsDevelopment() ? "http://localhost:18080/realms/demobank"
        : throw new InvalidOperationException("Missing allowlisted Identity:Authority."));
builder.Services.AddSingleton(new BankTenantRegistry(authority));

var tenantConnection = builder.Configuration.GetConnectionString("finance-demobank")
    ?? throw new InvalidOperationException("Missing finance-demobank connection string.");
var masterConnection = builder.Configuration.GetConnectionString("finance-master")
    ?? throw new InvalidOperationException("Missing finance-master connection string.");
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");

builder.Services.AddMarten(options =>
    {
        options.MultiTenantedDatabases(tenancy =>
            tenancy.AddSingleTenantDatabase(tenantConnection, "demobank"));
        options.Events.AddEventType<GLJournalPosted>();
        options.Events.MetadataConfig.UserNameEnabled = true;
        options.Events.MetadataConfig.HeadersEnabled = true;
        options.Events.MetadataConfig.CausationIdEnabled = true;
        options.Events.MetadataConfig.CorrelationIdEnabled = true;
    })
    .ApplyAllDatabaseChangesOnStartup()
    .IntegrateWithWolverine(options => options.MainDatabaseConnectionString = masterConnection);
builder.Services.AddResourceSetupOnStartup();
builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Finance.Service";
    options.EnableRelayOfUserName = true;
    options.Durability.Mode = DurabilityMode.Balanced;
    options.UseRabbitMq(new Uri(rabbitConnection))
        .DisableDeadLetterQueueing().AutoProvision();
    options.ListenToRabbitQueue("finance");
    options.ListenToRabbitQueue("finance.account-opened");
    options.Policies.UseDurableInboxOnAllListeners();
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.Policies.UseDurableLocalQueues();
    options.Policies.AutoApplyTransactions();
    options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/finance")).EnableEventStoreExplorer = true;
});

var app = builder.Build();
app.MapDefaultEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapGetJournalDiagnosticsEndpoint();
}
app.Run();

public partial class Program;
