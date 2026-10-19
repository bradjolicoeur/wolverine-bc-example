using CoreBanking.Finance.Service.Persistence;
using CoreBanking.Finance.Service.Messaging;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using JasperFx.MultiTenancy;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.ErrorHandling;
using Wolverine.Marten;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
var tenants = BankTenantRegistry.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(tenants);
builder.AddFinancePersistence(tenants);
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");
builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Finance.Service";
    options.EnableRelayOfUserName = true;
    options.Policies.OnException<UnknownTenantIdException>().MoveToErrorQueue();
    options.Policies.OnException<RejectedBankTenantException>().MoveToErrorQueue();
    options.Durability.Mode = DurabilityMode.Balanced;
    options.UseRabbitMq(new Uri(rabbitConnection))
        .DisableDeadLetterQueueing().AutoProvision();
    options.ListenToRabbitQueue("finance");
    options.ListenToRabbitQueue("finance.account-opened")
        .UseInterop((runtime, endpoint) =>
            new BankTenantEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants));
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
