using Marten.Exceptions;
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
using Npgsql;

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
    options.Policies.OnException<NpgsqlException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<TimeoutException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ConcurrentUpdateException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Durability.Mode = DurabilityMode.Balanced;
    options.UseRabbitMq(new Uri(rabbitConnection))
        .DisableDeadLetterQueueing().AutoProvision();
    options.ListenToRabbitQueue("finance")
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("finance.account-opened")
        .UseInterop((runtime, endpoint) =>
            new BankTenantEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.Policies.PropagateIncomingHeadersToOutgoing(
        "actor", "actor_id", "issuer", "tenant_id", "publisher", "source_event_id");
    options.Policies.AutoApplyTransactions();
    var critterWatch = options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/finance"));
    critterWatch.EnableEventStoreExplorer = true;
    critterWatch.AllowDurableEndpoints = true;
});

var app = builder.Build();
app.MapDefaultEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapGetJournalDiagnosticsEndpoint();
}
app.Run();

public partial class Program;
