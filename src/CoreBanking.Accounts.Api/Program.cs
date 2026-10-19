using CoreBanking.Accounts.Api.Features;
using CoreBanking.ServiceDefaults;
using CoreBanking.Contracts;
using JasperFx.Resources;
using Marten;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.Marten;
using Wolverine.RabbitMQ;
using Microsoft.IdentityModel.Tokens;
using Wolverine.Http;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var tenantConnection = builder.Configuration.GetConnectionString("accounts-demobank")
    ?? throw new InvalidOperationException("Missing accounts-demobank connection string.");
var masterConnection = builder.Configuration.GetConnectionString("accounts-master")
    ?? throw new InvalidOperationException("Missing accounts-master connection string.");
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");

builder.Services.AddMarten(options =>
    {
        options.MultiTenantedDatabases(tenancy =>
            tenancy.AddSingleTenantDatabase(tenantConnection, "demobank"));
        options.Events.AddEventType<CoreBanking.Accounts.Api.AccountOpened>();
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

var authority = builder.Configuration["Identity:Authority"]
    ?? throw new InvalidOperationException("Missing allowlisted Identity:Authority.");
var tenants = new BankTenantRegistry(authority);
builder.Services.AddSingleton(tenants);
builder.Services.AddAuthentication("demobank")
    .AddKeycloakJwtBearer("keycloak", "demobank", "demobank", options =>
    {
        options.Authority = authority;
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.Audience = "core-banking-api";
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = authority,
            ValidateAudience = true,
            ValidAudience = "core-banking-api",
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            NameClaimType = "preferred_username",
            RoleClaimType = "roles"
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("BankTenant", policy => policy
        .AddAuthenticationSchemes("demobank")
        .RequireAuthenticatedUser()
        .RequireAssertion(context => tenants.Allows(context.User)));
    options.AddPolicy("Teller", policy => policy
        .AddAuthenticationSchemes("demobank")
        .RequireAuthenticatedUser()
        .RequireRole("teller")
        .RequireAssertion(context => tenants.Allows(context.User)));
});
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
        options.TenantId.IsClaimTypeNamed("tenant_id");
    });
}
app.Run();

public partial class Program;
