using CoreBanking.Accruals.Service.Features;
using CoreBanking.Accruals.Service.Identity;
using CoreBanking.Accruals.Service.Messaging;
using CoreBanking.Accruals.Service.Persistence;
using CoreBanking.Accruals.Service;
using CoreBanking.ServiceDefaults;
using JasperFx.MultiTenancy;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Wolverine;
using Wolverine.CritterWatch;
using Wolverine.HealthChecks;
using Wolverine.ErrorHandling;
using Wolverine.Http;
using Wolverine.Marten;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Marten.Exceptions;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddHealthChecks().AddWolverine(tags: ["ready"]);
builder.Services.TryAddSingleton<TimeProvider>(TimeProvider.System);
var demoFaultSwitch = new DevelopmentFaultSwitch(DevelopmentFaultSwitch.IsEnabled(
    builder.Environment.EnvironmentName, builder.Configuration.GetValue<bool>("DemoFaults:Enabled")));
builder.Services.AddSingleton(demoFaultSwitch);
var tenants = BankTenantRegistry.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(tenants);
builder.AddAccrualsPersistence(tenants);
var brokerUserId = builder.Configuration["ServiceProvenance:BrokerUserId"];
if (brokerUserId != "accruals-service")
    throw new InvalidOperationException("Accruals must use its provisioned RabbitMQ service identity.");
var rabbitConnection = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");
var scheduleTimeZone = TimeZoneInfo.FindSystemTimeZoneById(AccrualDemoPolicy.TimeZoneId);

builder.Host.UseWolverine(options =>
{
    options.ServiceName = "CoreBanking.Accruals.Service";
    options.EnableRelayOfUserName = true;
    options.Durability.Mode = DurabilityMode.Balanced;
    options.Policies.UseDurableLocalQueues();
    options.Policies.OnException<SourceEventConflictException>().MoveToErrorQueue();
    options.Policies.OnException<UnknownTenantIdException>().MoveToErrorQueue();
    options.Policies.OnException<RejectedAccountEventException>().MoveToErrorQueue();
    options.Policies.OnException<DevelopmentDemoFaultException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500))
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
    // Batch acknowledgements contend on one stream; spread retries and allow a bounded drain window.
    options.Policies.OnException<JasperFx.ConcurrencyException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(250))
        .Then.ScheduleRetry(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20))
        .Then.MoveToErrorQueue().WithFullJitter();
    options.Policies.OnInnerException<JasperFx.ConcurrencyException>()
        .RetryWithCooldown(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(250))
        .Then.ScheduleRetry(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20))
        .Then.MoveToErrorQueue().WithFullJitter();
    var rabbitMq = options.UseRabbitMq(new Uri(rabbitConnection));
    rabbitMq.DisableDeadLetterQueueing().AutoProvision();
    rabbitMq.ConfigureSenders(senders => senders.UseInterop((runtime, endpoint) =>
        new RabbitMqServiceIdentityMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), brokerUserId)));
    options.ListenToRabbitQueue("accruals.account-events")
        .UseInterop((runtime, endpoint) =>
            new AccountEventEnvelopeMapper(new RabbitMqEnvelopeMapper(endpoint, runtime), tenants))
        .UseDurableInbox().DisableDeadLetterQueueing();
    options.PublishMessage<CoreBanking.Accounts.Contracts.V1.PostAccountAccrualV1>()
        .ToRabbitQueue("accounts.accruals").UseDurableOutbox();
    options.PublishMessage<CoreBanking.Accounts.Contracts.V1.CapitalizeInterestV1>()
        .ToRabbitQueue("accounts.accruals").UseDurableOutbox();
    options.PublishMessage<CoreBanking.Accruals.Contracts.V1.InterestAccruedV1>()
        .ToRabbitExchange("accruals.events", exchange => exchange.BindQueue("finance.accruals"))
        .UseDurableOutbox();
    options.PublishMessage<CoreBanking.Accruals.Contracts.V1.FeeAssessedV1>()
        .ToRabbitExchange("accruals.events", exchange => exchange.BindQueue("finance.accruals"))
        .UseDurableOutbox();
    options.PublishMessage<CoreBanking.Accruals.Contracts.V1.DailyAccrualCompletedV1>()
        .ToRabbitExchange("accruals.events", exchange => exchange.BindQueue("finance.accruals"))
        .UseDurableOutbox();
    options.PublishMessage<CoreBanking.Accruals.Contracts.V1.PeriodCapitalizationCompletedV1>()
        .ToRabbitExchange("accruals.events", exchange => exchange.BindQueue("finance.accruals"))
        .UseDurableOutbox();
    options.Policies.PropagateIncomingHeadersToOutgoing(
        "actor_kind", "actor", "actor_id", "issuer", "tenant_id",
        "service_actor_id", "service_subject_id", "service_issuer", "initiator_actor", "initiator_actor_id", "initiator_issuer");
    options.Policies.AutoApplyTransactions();

    foreach (var tenant in tenants.All)
    {
        var tenantId = tenant.TenantId;
        options.Schedules.ScheduleRecurring<ScheduledBankDay>(
            $"accruals-daily-{tenantId}", AccrualScheduleDefinitions.DailyCronExpression,
            occurrence => ScheduledBankDay.For(tenantId, occurrence, scheduleTimeZone, "Daily"), scheduleTimeZone);
        options.Schedules.ScheduleRecurring<ScheduledBankDay>(
            $"accruals-month-end-{tenantId}", AccrualScheduleDefinitions.MonthEndCronExpression,
            occurrence => ScheduledBankDay.For(tenantId, occurrence, scheduleTimeZone, "MonthEnd"), scheduleTimeZone);
    }

    var critterWatch = options.AddCritterWatchMonitoring(
        new Uri("rabbitmq://queue/critterwatch"),
        new Uri("rabbitmq://queue/accruals"));
    critterWatch.EnableEventStoreExplorer = true;
    critterWatch.AllowDurableEndpoints = true;
});

builder.Services.AddHostedService<BankRealmReadiness>();
builder.Services.AddWolverineHttp();
builder.AddBankAuthentication(tenants);

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.Use((context, next) => CoreBanking.Processes.ProcessHttp.ValidateServiceRequestAsync(
    context, next, app.Environment.IsDevelopment(), finance: false));
app.MapDefaultEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapDevelopmentMonthEndCapitalizationEndpoint();
    app.MapHistoricalFixturePreflight();
}
if (demoFaultSwitch.Enabled)
{
    app.MapPost("/api/dev/faults/accruals/daily", (
        ArmDailyAccrualFaultRequest request,
        HttpContext http,
        BankTenantRegistry bankTenants,
        DevelopmentFaultSwitch faults) =>
    {
        var tenantId = bankTenants.ResolveTenant(http.User);
        if (tenantId is null) return Results.Forbid();
        if (request.BusinessDate == default)
            return Results.BadRequest(new { error = "Provide an explicit business date." });

        var target = $"{tenantId}:{request.BusinessDate:yyyy-MM-dd}:Daily:calc-v1";
        return faults.Arm(target)
            ? Results.Accepted(value: new { armed = true, target = "next matching daily accrual" })
            : Results.Conflict(new { error = "A development fault is already armed." });
    }).RequireAuthorization(BankAuthentication.Policies.Operations);
    app.MapGet("/api/dev/faults/accruals/daily", (DevelopmentFaultSwitch faults) =>
        Results.Ok(faults.State())).RequireAuthorization(BankAuthentication.Policies.Operations);
}
app.MapWolverineEndpoints(options =>
{
    options.RequireAuthorizeOnAll();
    options.TenantId.IsClaimTypeNamed(BankTenantRegistry.CanonicalTenantClaim);
});
app.Run();

public partial class Program;
