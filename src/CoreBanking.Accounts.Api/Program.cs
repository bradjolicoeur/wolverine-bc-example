using Marten.Exceptions;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Accounts.Api.Identity;
using CoreBanking.Accounts.Api.Persistence;
using CoreBanking.ServiceDefaults;
using CoreBanking.Contracts;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.Marten;
using Wolverine.RabbitMQ;
using Wolverine.Http;
using Wolverine.ErrorHandling;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var tenants = BankTenantRegistry.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(tenants);
builder.AddAccountsPersistence(tenants);
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");
builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Accounts.Api";
    options.EnableRelayOfUserName = true;
    options.Durability.Mode = DurabilityMode.Balanced;
    options.Policies.OnException<NpgsqlException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<TimeoutException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ConcurrentUpdateException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.UseRabbitMq(new Uri(rabbitConnection))
        .DisableDeadLetterQueueing().AutoProvision();
    options.ListenToRabbitQueue("accounts")
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.PublishMessage<AccountOpened>()
        .ToRabbitExchange("accounts.events", exchange => exchange.BindQueue("finance.account-opened"))
        .UseDurableOutbox();
    options.Policies.PropagateIncomingHeadersToOutgoing(
        "actor", "actor_id", "issuer", "tenant_id", "publisher", "source_event_id");
    options.Policies.AutoApplyTransactions();
    var critterWatch = options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/accounts"));
    critterWatch.EnableEventStoreExplorer = true;
    critterWatch.AllowDurableEndpoints = true;
});

builder.AddBankAuthentication(tenants);
builder.Services.AddWolverineHttp();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapPingEndpoint();
if (app.Environment.IsDevelopment())
{
    app.MapWolverineEndpoints(options =>
    {
        options.RequireAuthorizeOnAll();
        options.TenantId.IsClaimTypeNamed(BankTenantRegistry.CanonicalTenantClaim);
    });
}
app.Run();

public partial class Program;
