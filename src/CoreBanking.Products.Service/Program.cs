using Marten.Exceptions;
using CoreBanking.Products.Service.Features;
using CoreBanking.Products.Service.Identity;
using CoreBanking.Products.Service.Messaging;
using CoreBanking.Products.Service.Persistence;
using CoreBanking.ServiceDefaults;
using CoreBanking.Products.Contracts.V1;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.HealthChecks;
using Wolverine.Marten;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Http;
using Wolverine.ErrorHandling;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddHealthChecks().AddWolverine(tags: ["ready"]);

var tenants = BankTenantRegistry.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(tenants);
builder.AddProductsPersistence(tenants);
builder.Services.Configure<ProductMetadataPublicationOptions>(builder.Configuration.GetSection("ProductMetadataPublication"));
var brokerUserId = builder.Configuration["ServiceProvenance:BrokerUserId"];
if (brokerUserId != "products-service")
    throw new InvalidOperationException("Products must use its provisioned RabbitMQ service identity.");
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");
builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Products.Service";
    options.EnableRelayOfUserName = true;
    options.Durability.Mode = DurabilityMode.Balanced;
    options.Policies.OnException<RejectedProductCommandException>().MoveToErrorQueue();
    options.Policies.OnException<NpgsqlException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<TimeoutException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ConcurrentUpdateException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    // Concurrent drafts can collide on the stream before the receipt insert is reached.
    // A fresh attempt re-reads the committed receipt and resolves exact/changed replay.
    options.Policies.OnException<ExistingStreamIdCollisionException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<JasperFx.DocumentAlreadyExistsException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<JasperFx.ConcurrencyException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnInnerException<JasperFx.DocumentAlreadyExistsException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    var rabbitMq = options.UseRabbitMq(new Uri(rabbitConnection));
    rabbitMq.DisableDeadLetterQueueing();
    if (builder.Environment.IsDevelopment()) rabbitMq.AutoProvision();
    rabbitMq.ConfigureSenders(senders => senders.UseInterop((runtime, endpoint) =>
        new RabbitMqServiceIdentityMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), brokerUserId)));
    options.ListenToRabbitQueue("products")
        .UseInterop((runtime, endpoint) =>
            new RabbitMqServiceIdentityMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.PublishMessage<ProductVersionPublishedV1>()
        .ToRabbitExchange("products.events", exchange => exchange.BindQueue("accounts.product-catalog"))
        .UseDurableOutbox();
    options.PublishMessage<ProductDisplayMetadataPublishedV1>()
        .ToRabbitExchange("products.events", exchange => exchange.BindQueue("accounts.product-catalog"))
        .UseDurableOutbox();
    options.PublishMessage<ProductRetiredV1>()
        .ToRabbitExchange("products.events", exchange => exchange.BindQueue("accounts.product-catalog"))
        .UseDurableOutbox();
    options.Policies.PropagateIncomingHeadersToOutgoing(
        "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "source_event_id");
    options.Policies.AutoApplyTransactions();
    var critterWatch = options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/products"));
    critterWatch.EnableEventStoreExplorer = true;
    critterWatch.AllowDurableEndpoints = true;
});

builder.AddBankAuthentication(tenants);
builder.Services.AddHostedService<BankRealmReadiness>();
builder.Services.AddWolverineHttp();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapWolverineEndpoints(options =>
{
    options.RequireAuthorizeOnAll();
    options.TenantId.IsClaimTypeNamed(BankTenantRegistry.CanonicalTenantClaim);
});
app.Run();

public partial class Program;
