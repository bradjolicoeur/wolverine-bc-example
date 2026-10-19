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
    options.UseRabbitMq(new Uri(rabbitConnection))
        .DisableDeadLetterQueueing().AutoProvision();
    options.ListenToRabbitQueue("accounts");
    options.PublishMessage<AccountOpened>()
        .ToRabbitExchange("accounts.events", exchange => exchange.BindQueue("finance.account-opened"));
    options.Policies.UseDurableInboxOnAllListeners();
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.Policies.UseDurableLocalQueues();
    options.Policies.AutoApplyTransactions();
    options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/accounts")).EnableEventStoreExplorer = true;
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
