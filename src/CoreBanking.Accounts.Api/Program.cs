using Marten.Exceptions;
using JasperFx.MultiTenancy;
using CoreBanking.Accounts.Api.Features;
using CoreBanking.Accounts.Api.Identity;
using CoreBanking.Accounts.Api.Messaging;
using CoreBanking.Accounts.Api.Persistence;
using CoreBanking.ServiceDefaults;
using CoreBanking.Accounts.Contracts;
using CoreBanking.Accounts.Contracts.V1;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.HealthChecks;
using Wolverine.Marten;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Http;
using Wolverine.Http.Marten;
using Wolverine.ErrorHandling;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddHealthChecks().AddWolverine(tags: ["ready"]);

var tenants = BankTenantRegistry.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(tenants);
builder.AddAccountsPersistence(tenants);
var brokerUserId = builder.Configuration["ServiceProvenance:BrokerUserId"];
if (brokerUserId != "accounts-service")
    throw new InvalidOperationException("Accounts must use its provisioned RabbitMQ service identity.");
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");
builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Accounts.Api";
    options.EnableRelayOfUserName = true;
    options.Durability.Mode = DurabilityMode.Balanced;
    options.Policies.OnException<UnknownTenantIdException>().MoveToErrorQueue();
    options.Policies.OnException<RejectedPartyEnvelopeException>().MoveToErrorQueue();
    options.Policies.OnException<RejectedProductEnvelopeException>().MoveToErrorQueue();
    options.Policies.OnException<RejectedAccrualCommandException>().MoveToErrorQueue();
    options.Policies.OnException<NpgsqlException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<TimeoutException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ExistingStreamIdCollisionException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<JasperFx.DocumentAlreadyExistsException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnInnerException<JasperFx.DocumentAlreadyExistsException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<JasperFx.ConcurrencyException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ConcurrentUpdateException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    var rabbitMq = options.UseRabbitMq(new Uri(rabbitConnection));
    rabbitMq.DisableDeadLetterQueueing().AutoProvision();
    rabbitMq.ConfigureSenders(senders => senders.UseInterop((runtime, endpoint) =>
        new RabbitMqServiceIdentityMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), brokerUserId)));
    options.ListenToRabbitQueue("accounts")
        .UseInterop((runtime, endpoint) =>
            new RabbitMqServiceIdentityMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("accounts.party-eligibility")
        .UseInterop((runtime, endpoint) =>
            new PartyEligibilityEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("accounts.product-catalog")
        .UseInterop((runtime, endpoint) =>
            new ProductCatalogEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("accounts.accruals")
        .UseInterop((runtime, endpoint) =>
            new AccrualCommandEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants))
        .UseDurableInbox().DisableDeadLetterQueueing();
    rabbitMq.DeclareExchange("accounts.events.v2", exchange =>
    {
        exchange.ExchangeType = ExchangeType.Topic;
        exchange.BindQueue("finance.account-opened", "account-opened");
        exchange.BindQueue("finance.account-transactions", "account-transactions");
        exchange.BindQueue("accruals.account-events", "#");
    });
    options.PublishMessage<AccountOpened>()
        .ToRabbitRoutingKey("accounts.events.v2", "account-opened", exchange => exchange.ExchangeType = ExchangeType.Topic)
        .UseDurableOutbox();
    options.PublishMessage<AccountTransactionPostedV1>()
        .ToRabbitRoutingKey("accounts.events.v2", "account-transactions", exchange => exchange.ExchangeType = ExchangeType.Topic)
        .UseDurableOutbox();
    options.PublishMessage<AccountLifecycleChangedV1>()
        .ToRabbitRoutingKey("accounts.events.v2", "account-lifecycle", exchange => exchange.ExchangeType = ExchangeType.Topic)
        .UseDurableOutbox();
    options.PublishMessage<AccountAccrualPostedV1>()
        .ToRabbitRoutingKey("accounts.events.v2", "account-accrual", exchange => exchange.ExchangeType = ExchangeType.Topic)
        .UseDurableOutbox();
    options.Policies.PropagateIncomingHeadersToOutgoing(
        "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "source_event_id",
        "initiator_actor", "initiator_actor_id", "initiator_issuer");
    options.Policies.AutoApplyTransactions();
    var critterWatch = options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/accounts"));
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
app.MapPingEndpoint();
app.MapWolverineEndpoints(options =>
{
    // AutoApplyTransactions marks HTTP chains after the default concurrency filter is evaluated.
    options.MapMartenConcurrencyFailuresToConflict(_ => true);
    options.RequireAuthorizeOnAll();
    options.TenantId.IsClaimTypeNamed(BankTenantRegistry.CanonicalTenantClaim);
});
app.Run();

public partial class Program;
