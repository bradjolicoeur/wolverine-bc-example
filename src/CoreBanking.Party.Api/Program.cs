using Marten.Exceptions;
using CoreBanking.Party.Api.Features;
using CoreBanking.Party.Api.Identity;
using CoreBanking.Party.Api.Messaging;
using CoreBanking.Party.Api.Persistence;
using CoreBanking.ServiceDefaults;
using CoreBanking.Party.Contracts.V1;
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
builder.AddPartyPersistence(tenants);
var brokerUserId = builder.Configuration["ServiceProvenance:BrokerUserId"];
if (brokerUserId != "party-service")
    throw new InvalidOperationException("Party must use its provisioned RabbitMQ service identity.");
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");
builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Party.Api";
    options.EnableRelayOfUserName = true;
    options.Durability.Mode = DurabilityMode.Balanced;
    options.Policies.OnException<RejectedPartyCommandException>().MoveToErrorQueue();
    options.Policies.OnException<NpgsqlException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<TimeoutException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<JasperFx.ConcurrencyException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnInnerException<JasperFx.ConcurrencyException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<JasperFx.DocumentAlreadyExistsException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnInnerException<JasperFx.DocumentAlreadyExistsException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ConcurrentUpdateException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    var rabbitMq = options.UseRabbitMq(new Uri(rabbitConnection));
    rabbitMq.DisableDeadLetterQueueing().AutoProvision();
    rabbitMq.ConfigureSenders(senders => senders.UseInterop((runtime, endpoint) =>
        new RabbitMqServiceIdentityMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), brokerUserId)));
    options.ListenToRabbitQueue("party")
        .UseInterop((runtime, endpoint) =>
            new RabbitMqServiceIdentityMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.LocalQueue("kyc").UseDurableInbox();
    options.PublishMessage<CoreBanking.Party.Api.Features.RunSyntheticKyc>().ToLocalQueue("kyc");
    options.PublishMessage<PartyEligibleV1>()
        .ToRabbitExchange("party.events", exchange => exchange.BindQueue("accounts.party-eligibility"))
        .UseDurableOutbox();
    options.PublishMessage<PartyIneligibleV1>()
        .ToRabbitExchange("party.events", exchange => exchange.BindQueue("accounts.party-eligibility"))
        .UseDurableOutbox();
    options.Policies.PropagateIncomingHeadersToOutgoing(
        "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "source_event_id");
    options.Policies.AutoApplyTransactions();
    var critterWatch = options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/party"));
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
