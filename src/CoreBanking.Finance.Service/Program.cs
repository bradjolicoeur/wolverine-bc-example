using CoreBanking.Finance.Contracts;
using CoreBanking.Finance.Contracts.V1;
using Marten.Exceptions;
using Microsoft.Extensions.DependencyInjection.Extensions;
using CoreBanking.Finance.Service;
using CoreBanking.Finance.Service.Persistence;
using CoreBanking.Finance.Service.Messaging;
using CoreBanking.Finance.Service.Features;
using CoreBanking.ServiceDefaults;
using JasperFx.MultiTenancy;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.HealthChecks;
using Wolverine.ErrorHandling;
using Wolverine.Marten;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Npgsql;
using Wolverine.Http;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddHealthChecks().AddWolverine(tags: ["ready"]);
builder.Services.TryAddSingleton<TimeProvider>(TimeProvider.System);
var demoFaultSwitch = new DevelopmentFaultSwitch(DevelopmentFaultSwitch.IsEnabled(
    builder.Environment.EnvironmentName, builder.Configuration.GetValue<bool>("DemoFaults:Enabled")));
var demoFaultFirstRetryDelay = DevelopmentDemoFaultRetryPolicy.ResolveFirstRetryDelay(
    demoFaultSwitch.Enabled,
    builder.Configuration.GetValue<int?>("DemoFaults:FirstRetryDelayMilliseconds"));
builder.Services.AddSingleton(demoFaultSwitch);
var tenants = BankTenantRegistry.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(tenants);
builder.AddFinancePersistence(tenants);
builder.AddBankAuthentication(tenants);
builder.Services.AddWolverineHttp();
builder.Services.AddHttpClient("finance-jobs-token");
builder.Services.AddSingleton<FinanceJobsIdentityProvider>();
builder.Services.TryAddSingleton<IFinanceJobsIdentityProvider>(services => services.GetRequiredService<FinanceJobsIdentityProvider>());
var brokerUserId = builder.Configuration["ServiceProvenance:BrokerUserId"];
if (brokerUserId != "finance-service")
    throw new InvalidOperationException("Finance must use its provisioned RabbitMQ service identity.");
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");
builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Finance.Service";
    options.EnableRelayOfUserName = true;
    options.Policies.OnException<SourceEventConflictException>().MoveToErrorQueue();
    options.Policies.OnException<UnknownTenantIdException>().MoveToErrorQueue();
    options.Policies.OnException<RejectedBankTenantException>().MoveToErrorQueue();
    options.Policies.OnException<DevelopmentDemoFaultException>()
        .RetryWithCooldown(demoFaultFirstRetryDelay, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<NpgsqlException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<TimeoutException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ConcurrentUpdateException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<JasperFx.Events.EventStreamUnexpectedMaxEventIdException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Policies.OnException<ExistingStreamIdCollisionException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
        .Then.MoveToErrorQueue();
    options.Durability.Mode = DurabilityMode.Balanced;
    var rabbitMq = options.UseRabbitMq(new Uri(rabbitConnection));
    rabbitMq.DisableDeadLetterQueueing().AutoProvision();
    rabbitMq.ConfigureSenders(senders => senders.UseInterop((runtime, endpoint) =>
        new FinanceJobEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants, brokerUserId)));
    options.ListenToRabbitQueue("finance")
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("finance.account-opened")
        .UseInterop((runtime, endpoint) =>
            new BankTenantEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants, brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("finance.account-transactions")
        .UseInterop((runtime, endpoint) =>
            new BankTenantEnvelopeMapper(
                new RabbitMqEnvelopeMapper(endpoint, runtime), tenants, brokerUserId, accountTransactionPosted: true))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("finance.accruals")
        .UseInterop((runtime, endpoint) =>
            new AccrualFactEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants, brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("finance.period-close")
        .UseInterop((runtime, endpoint) =>
            new FinanceControlEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants, brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("finance.statements")
        .UseInterop((runtime, endpoint) =>
            new FinanceControlEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants, brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.ListenToRabbitQueue("finance.eod")
        .UseInterop((runtime, endpoint) =>
            new FinanceJobEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants, brokerUserId))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.PublishMessage<EndOfDayRunRequested>()
        .ToRabbitQueue("finance.eod")
        .UseDurableOutbox();
    options.PublishMessage<CloseAccountingPeriodV1>()
        .ToRabbitQueue("finance.period-close")
        .UseDurableOutbox();
    options.PublishMessage<IssueStatementV1>()
        .ToRabbitQueue("finance.statements")
        .UseDurableOutbox();
    options.PublishMessage<ReissueStatementV1>()
        .ToRabbitQueue("finance.statements")
        .UseDurableOutbox();
    options.PublishMessage<AccountingPeriodClosedV1>()
        .ToRabbitExchange("finance.events")
        .UseDurableOutbox();
    options.PublishMessage<StatementAvailableV1>()
        .ToRabbitExchange("finance.events")
        .UseDurableOutbox();
    options.Policies.PropagateIncomingHeadersToOutgoing(
        "actor_kind", "actor", "actor_id", "issuer", "tenant_id", "source_event_id",
        "service_actor_id", "service_subject_id", "service_issuer", "initiator_actor", "initiator_actor_id", "initiator_issuer", "causation_id");
    options.Policies.AutoApplyTransactions();
    var critterWatch = options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/finance"));
    critterWatch.EnableEventStoreExplorer = true;
    critterWatch.AllowDurableEndpoints = true;
});

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.Use((context, next) => CoreBanking.Processes.ProcessHttp.ValidateServiceRequestAsync(
    context, next, app.Environment.IsDevelopment(), finance: true));
app.MapDefaultEndpoints();
if (demoFaultSwitch.Enabled)
{
    app.MapPost("/api/dev/faults/eod", (
        HttpContext http,
        BankTenantRegistry bankTenants,
        DevelopmentFaultSwitch faults) =>
    {
        var tenantId = bankTenants.ResolveTenant(http.User);
        if (tenantId is null) return Results.Forbid();
        return faults.Arm(tenantId)
            ? Results.Accepted(value: new { armed = true, target = "next EOD request for this bank" })
            : Results.Conflict(new { error = "A development fault is already armed." });
    })
        .RequireAuthorization(BankAuthentication.Policies.Operations);
    app.MapGet("/api/dev/faults/eod", (DevelopmentFaultSwitch faults) =>
        Results.Ok(faults.State())).RequireAuthorization(BankAuthentication.Policies.Operations);
}
if (app.Environment.IsDevelopment())
{
    app.MapGetJournalDiagnosticsEndpoint();
    app.MapHistoricalFixturePreflight();
}
app.MapWolverineEndpoints(options =>
{
    options.RequireAuthorizeOnAll();
    options.TenantId.IsClaimTypeNamed(BankTenantRegistry.CanonicalTenantClaim);
});
app.Run();

public partial class Program;
