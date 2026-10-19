# Proposal 01 — Multi-tenant food delivery

## Summary / elevator pitch

Build a small marketplace in which independent restaurant groups publish menus, accept orders, prepare food, dispatch couriers, and reconcile settlement. Each restaurant group is a tenant, while an order's lifecycle crosses independently owned services through RabbitMQ. A single demo order makes HTTP, Marten event streams, transactional messaging, tenant propagation, retries, and operational visibility tangible.

**One-line demo:** create an order for tenant `northside`, watch Ordering publish it, Kitchen acknowledge preparation, Dispatch assign a courier, and Settlement record the completed sale.

## Why this teaches the Critter Stack

- It has a natural request/command boundary (customer HTTP order) and asynchronous boundaries (prepare, dispatch, settle).
- Order lifecycle is an obvious event stream: immutable facts explain current status and support an audit/replay demonstration.
- Restaurant-group isolation makes multi-tenancy a business rule, not a framework checkbox.
- Independent services need independently owned data; RabbitMQ integration events avoid cross-database reads and accidental shared transactions.
- Failures are easy to stage safely: pause Kitchen, inject a transient failure, retry, then inspect the durable queue/dead-letter path.
- Projections can show order status and tenant-level operating metrics without turning the event store into a cross-context query API.

## Bounded contexts (4)

Each context is a separately deployable ASP.NET Core service with its own Marten configuration and PostgreSQL database. Aspire may run the databases on one PostgreSQL server in development, but a service never queries another service's database. Names below are logical database names; a schema-per-service variant is possible, but database-per-context best demonstrates ownership.

| Context / service | Responsibilities and owned data | Marten/Postgres boundary |
|---|---|---|
| **Ordering** (`Ordering.Api`) | Accept orders; validate menu/price snapshot; own order status, item lines, idempotency keys, customer-facing read model. | `ordering` DB; `ordering` schema. `Order` event streams and order-status projections. |
| **Kitchen** (`Kitchen.Service`) | Own kitchen ticket, preparation decisions, estimated readiness and station workload. Never writes Ordering state. | `kitchen` DB/schema; `KitchenTicket` stream and active-ticket projection. |
| **Dispatch** (`Dispatch.Service`) | Own delivery assignment, courier handoff, pickup/dropoff facts and delivery status. | `dispatch` DB/schema; `Delivery` stream and courier-availability projection. |
| **Settlement** (`Settlement.Service`) | Own merchant payable, platform fee, payout batch and reconciliation; no card data in this teaching scope. | `settlement` DB/schema; settlement streams and tenant payout projection. |

**Tenant ownership:** a restaurant group owns menu, kitchen, dispatch, and settlement records for its tenant. Ordering stores the tenant id with each order. Customer identity is a separate opaque id; this proposal does not implement a customer/identity context.

## Context map and integration style

```mermaid
flowchart LR
  Client[Customer / merchant UI] -->|HTTP commands| O[Ordering]
  O -->|OrderAccepted| K[Kitchen]
  K -->|MealReady| D[Dispatch]
  D -->|DeliveryCompleted| S[Settlement]
  K -->|PreparationRejected| O
  D -->|DeliveryFailed| O
  S -->|SettlementRecorded| O
  O -.->|OrderStatusUpdated read notification| Client
```

- **Commands are private to a receiver** and express intent (`StartKitchenTicket`, `AssignCourier`, `RecordSettlement`). Use a command only when the sender expects one responsible receiver and wants to request work.
- **Published integration events** (`OrderAccepted`, `MealReady`, `DeliveryCompleted`, `PreparationRejected`, `DeliveryFailed`, `SettlementRecorded`) are versioned contracts in `FoodDelivery.Contracts`. They state a fact and may have multiple subscribers.
- Wolverine publishes/consumes these over RabbitMQ. Treat each context's destination queue as owned/configured by that service; bind subscriptions deliberately. Do not expose Marten event CLR types as cross-service contracts.
- For reliable local commit plus publish, use Wolverine's Marten integration/outbox in the producer context. No distributed transaction spans services; a consumer commits its inbox/deduplication state and its own documents/events.
- Include stable `TenantId`, `OrderId`, `MessageId`/correlation metadata and schema version in integration contracts. Avoid sharing internal aggregates or database identifiers beyond stable business ids.

## Capability coverage

| Capability | Concrete demonstration |
|---|---|
| HTTP / Wolverine.Http | Ordering exposes `POST /tenants/{tenantId}/orders`, `GET /tenants/{tenantId}/orders/{orderId}`, and a merchant `POST .../orders/{id}/ready`. Route to Wolverine endpoint handlers and map with `MapWolverineEndpoints()`. |
| Messaging | Ordering publishes `OrderAccepted`; Kitchen handles it and publishes `MealReady`; Dispatch consumes that and emits delivery facts. Show queue latency and redelivery. |
| Multi-tenancy | Restaurant-group tenant ids partition each service's documents/events. Resolve tenant from authenticated identity + route, not an untrusted header alone. |
| Event sourcing | Ordering's `Order` stream records acceptance, preparation, cancellation, dispatch, and completion facts. Kitchen and Dispatch also own streams for their local lifecycles. |
| CritterWatch | Wolverine’s [health-check guide](https://wolverinefx.net/guide/health-checks.html) documents broker/listener probes for interactive monitors such as CritterWatch. The JasperFx [Fleet.RabbitMq service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) registers `Wolverine.CritterWatch` and calls `opts.AddCritterWatchMonitoring("rabbitmq://queue/critterwatch".ToUri(), "rabbitmq://queue/<service_queue>".ToUri()).EnableEventStoreExplorer = true;` (the service listens on its own queue). The separate console uses `CritterWatch` + `WolverineFx.RabbitMQ`, `builder.AddCritterWatch(...)`, and `app.UseCritterWatch()` ([project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj), [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs)). Read-only monitoring is free; admin operations and MCP need a commercial license ([access/licensing](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)). |
| Aspire | AppHost provisions PostgreSQL and RabbitMQ plus the four service projects; service discovery supplies endpoints/connection references. Run using `dotnet run --project src/FoodDelivery.AppHost` with Docker/Podman-compatible container runtime installed. |
| Sagas / process managers (optional) | Ordering-owned `OrderFulfillment` process manager tracks kitchen → dispatch → settlement and sends timeout/cancel commands. Keep its state and compensation policy in Ordering, not in a shared orchestrator database. |
| Scheduled messages (optional) | Schedule `CancelUnconfirmedOrder` with Wolverine’s documented `IMessageBus.ScheduleAsync(message, dueTime)` API ([Wolverine guide](https://wolverinefx.net/llms-full.txt)); **⚠️ Verify** durable-storage configuration and cancellation semantics for the pinned version before relying on timer cancellation. |
| Durable outbox/inbox | Ordering commits `OrderAccepted` and its outgoing message in one Marten/Wolverine transaction; consumer inbox prevents replayed deliveries from creating duplicate tickets. |
| Projections / async daemon | Inline aggregate state plus async `OrderStatus` and tenant operational summary projections; use Marten daemon in the owning service, not a cross-context projection over shared tables. |
| Error handling / retries / dead letters | Inject a transient Kitchen exception and observe retry; poison/invalid commands follow the configured retry policy and dead-letter handling. Wolverine RabbitMQ uses native dead-letter exchanges by default: it declares `wolverine-dead-letter-queue` and adds `x-dead-letter-exchange` to non-system queues (native handling is bypassed for `Buffered`/`Durable` endpoints). The [JasperFx service sample](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) explicitly disables native dead-lettering and routes handler failures with `.MoveToErrorQueue()` ([handler](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripMessageHandler.cs)); choose the policy deliberately. See [RabbitMQ dead-letter docs](https://wolverinefx.net/guide/messaging/transports/rabbitmq/deadletterqueues.html). CritterWatch labels this view “Dead Letters” ([UI guide](https://critterwatch.jasperfx.net/ui/dead-letters)). Preserve tenant/correlation metadata for diagnosis. |
| Idempotency | HTTP `Idempotency-Key` on order creation and message-level consumer dedupe for `OrderAccepted`/`MealReady`; enforce uniqueness in Ordering/Kitchen owned storage. |

## Tenancy model and propagation

Use Marten conjoined tenancy within each context’s database: configure documents with `opts.Schema.For<T>().MultiTenanted()` (or `opts.Policies.AllDocumentsAreMultiTenanted()`) and event streams separately with `opts.Events.TenancyStyle = TenancyStyle.Conjoined`; scope sessions to the verified tenant id. See [Marten document tenancy](https://martendb.io/documents/multi-tenancy.html) and [event tenancy](https://martendb.io/events/multitenancy.html). This is economical for an example; database-per-tenant remains an isolation option with greater operational cost.

1. HTTP route includes `tenantId`; authentication authorizes that principal for the restaurant group. A Wolverine endpoint resolves the verified id before opening a tenant-aware Marten session.
2. Outgoing integration contracts include the business `TenantId` field even if Wolverine envelope metadata carries it too. This is explicit, portable, and auditable.
3. Set Wolverine envelope tenant metadata from that validated value and restore it on RabbitMQ receipt so consumer handlers open the matching tenant session. The guide confirms `Envelope.TenantId` is transmitted and `IMessageContext.TenantId` is available to consumers; `IMessageBus.TenantId` tags outgoing messages. Configure these from the validated identity, not an untrusted body/header.
4. Reject missing, mismatched, or unauthorized tenant identity before persistence or publishing. Logs and demo fixtures should use synthetic tenant ids only.

## Key streams, aggregates, and sample events

| Aggregate / stream | Representative events |
|---|---|
| `Order` (`OrderId`) | `OrderPlaced`, `OrderAccepted`, `ItemSubstituted`, `PreparationRequested`, `MealReady`, `DeliveryAssigned`, `DeliveryCompleted`, `OrderCancelled`, `RefundRequested` |
| `KitchenTicket` (`TicketId`) | `TicketOpened`, `PreparationStarted`, `ItemReady`, `TicketRejected`, `TicketCompleted` |
| `Delivery` (`DeliveryId`) | `DeliveryRequested`, `CourierAssigned`, `PickupConfirmed`, `DropoffConfirmed`, `DeliveryFailed` |
| `MerchantSettlement` (`SettlementId`) | `SaleCaptured`, `PlatformFeeCalculated`, `PayoutQueued`, `PayoutReleased`, `SettlementReconciled` |

`OrderPlaced` contains a price/menu snapshot and ids, not a live reference to another context's menu. Published `OrderAccepted` may carry order id, tenant id, amount/currency, item descriptions, requested time, and contract version; exclude payment secrets and unnecessary customer PII.

## Demo scenarios / walkthroughs

1. **Happy path:** submit `POST /tenants/northside/orders` with an idempotency key. In Ordering, inspect `OrderPlaced` then `OrderAccepted` and its outbox record. In CritterWatch, show Rabbit delivery to Kitchen, `KitchenTicket` creation, `MealReady`, Dispatch delivery completion, and Settlement's committed event/projection. Query the HTTP status endpoint at each step.
2. **Tenant isolation:** create same-named orders/menu items under `northside` and `harbor`. Show each tenant's HTTP read model returns only its records, while an unauthorized tenant route is rejected. Show each service's own tenant-partitioned records; no DB is shared across contexts.
3. **Resilience / duplicate:** pause Kitchen, place an order, and inspect pending delivery/outbox/queue. Resume Kitchen after a transient failure and see retry. Replay `OrderAccepted` with the same message id and verify one ticket. Optionally force a poison message and inspect dead-letter handling and recovery.

## Proposed solution layout

```text
src/
  FoodDelivery.AppHost/             # Aspire orchestration
  FoodDelivery.CritterWatchConsole/             # ASP.NET Core CritterWatch host with its own store
  FoodDelivery.ServiceDefaults/     # shared health, telemetry, service defaults only
  FoodDelivery.Contracts/           # versioned integration messages; no persistence types
  FoodDelivery.Ordering.Api/        # Wolverine.Http + Marten event store
  FoodDelivery.Kitchen.Service/     # Rabbit handlers + Marten
  FoodDelivery.Dispatch.Service/    # Rabbit handlers + Marten
  FoodDelivery.Settlement.Service/ # Rabbit handlers + Marten
 tests/
  FoodDelivery.Contracts.Tests/
  FoodDelivery.Ordering.Tests/
  FoodDelivery.IntegrationTests/   # Aspire/test host, Rabbit + PostgreSQL flows
```

Keep `ServiceDefaults` free of business logic and avoid a shared “domain” project. Each service owns migrations/configuration, aggregates, projections, handlers, and outbound event mapping. Contract tests validate serialization/backward compatibility; integration tests cover outbox/inbox and tenant isolation.

## Aspire resource topology

```mermaid
flowchart TB
  AppHost --> PG[(PostgreSQL server)]
  PG --> ODB[(ordering DB)]
  PG --> KDB[(kitchen DB)]
  PG --> DDB[(dispatch DB)]
  PG --> SDB[(settlement DB)]
  AppHost --> RMQ[(RabbitMQ)]
  AppHost --> O[Ordering.Api]
  AppHost --> K[Kitchen.Service]
  AppHost --> D[Dispatch.Service]
  AppHost --> S[Settlement.Service]
  O <--> RMQ
  K <--> RMQ
  D <--> RMQ
  S <--> RMQ
  AppHost --> CW[CritterWatchConsole]
  PG --> CWDB[(critterwatch console DB)]
  CW <--> RMQ
```

The official [PostgreSQL](https://aspire.dev/integrations/databases/postgres/postgres-host/) and [RabbitMQ](https://aspire.dev/integrations/messaging/rabbitmq/rabbitmq-host/) integrations use `Aspire.Hosting.PostgreSQL` / `Aspire.Hosting.RabbitMQ` and `AddPostgres()` / `AddRabbitMQ()`. The [JasperFx AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs) creates a separate `critterwatch` database and adds `Projects.CritterWatchConsole` as a normal project, with Postgres/RabbitMQ references, readiness waits and external HTTP endpoints; see its [AppHost project file](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/AppHost.csproj). This is project hosting, not a special CritterWatch resource API. The sample optionally propagates `JASPERFX__LICENSEKEY` to monitored services; without it, services still start/register but paid operator actions remain gated.

## Risks, trade-offs, complexity

- **Medium-high complexity.** Four contexts and a process manager make a rich demo but require enough UI/scripts to keep the story legible.
- Restaurant tenancy is clear for merchant operations but customer-facing cross-restaurant carts would complicate tenant ownership; exclude multi-merchant carts in v1.
- Payment integration adds secrets/compliance and obscures the core stack; model settlement facts only, no real payment provider.
- Event snapshots/projections can become stale; make HTTP status responses explicitly asynchronous and display a last-updated timestamp.
- Cross-context orchestration is eventual, not atomic. Demonstrate compensation and duplicate handling rather than promise distributed rollback.
- CritterWatch is a separate ASP.NET Core console that can run locally or as an Aspire project. Read-only monitoring is free without a license; administrative operations and MCP require a commercial license, and JasperFx offers a trial ([quick start](https://critterwatch.jasperfx.net/guide/quickstart), [plans](https://jasperfx.net/our-products/#critterwatch-plans)). Keep the non-CritterWatch health/logging fallback usable.

## API / documentation notes

The authoritative [Wolverine LLM guide](https://wolverinefx.net/llms-full.txt) documents Marten `.IntegrateWithWolverine()`, `UseRabbitMq(...).AutoProvision()`, `MapWolverineEndpoints()`, `Envelope.TenantId` / `IMessageContext.TenantId` propagation, and the aggregate-handler workflow. It favors provider-agnostic `[WriteAggregate]` for new code. `AutoProvision()` is for development; pin compatible package versions. Marten tenancy details: [Marten multi-tenancy](https://martendb.io/documents/multi-tenancy.html); event sourcing: [Marten events](https://martendb.io/events/). For concrete package and registration patterns, see the JasperFx [monitored service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripService.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs), the [console project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs), and [AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs). The NuGet package pins are in [Directory.Packages.props](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Directory.Packages.props); read-only mode is free, while administrative actions/MCP require a commercial license ([official overview](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)).

## Vertical-slice implementation sketch

A first cut should be one request and one Rabbit round-trip, not all four services at once:

1. Ordering accepts `PlaceOrder` and validates tenant authorization and the submitted menu/price snapshot.
2. An event-sourced decision appends `OrderPlaced`; the same transaction publishes `OrderAccepted` through Wolverine's Marten-integrated outbox.
3. Kitchen consumes the contract, creates its own ticket stream, then publishes `KitchenTicketOpened` or an explicit rejection fact.
4. Add Dispatch and Settlement only after the outbox/inbox and contract versioning test passes.

Illustrative bootstrap (not a copy/paste guarantee; pin NuGet versions and verify overloads):

```csharp
builder.Host.UseWolverine(opts =>
{
    opts.UseRabbitMq(builder.Configuration.GetConnectionString("messaging")!).AutoProvision(); // Development only
    opts.Services.AddMarten(m =>
    {
        m.Connection(builder.Configuration.GetConnectionString("ordering")!);
        // Register tenant-aware documents, streams and projections here.
    }).IntegrateWithWolverine();
    opts.Policies.AutoApplyTransactions();
});

var app = builder.Build();
app.MapWolverineEndpoints();
app.Run();
```

The authoritative guide confirms `UseRabbitMq(connectionString).AutoProvision()`, `.IntegrateWithWolverine()` and `MapWolverineEndpoints()`. `AutoProvision()` is for the local development topology only; verify the exact overloads and Marten tenancy registration against the pinned package versions before treating this sketch as runnable. Add the same Rabbit transport and a distinct Marten connection per context. Configure development topology explicitly instead of allowing production services to create arbitrary queues.

## Contract and operational guardrails

- Contract event names describe past-tense facts; command names describe imperative requests. Include `ContractVersion` and additive-evolution rules, and retain old consumer compatibility during rollout.
- Order placement is idempotent per tenant plus caller idempotency key. On a repeated key, return the existing order rather than publishing a second `OrderAccepted`.
- The consumer should verify tenant authorization/trust at the message boundary, validate contract version and required fields, then record durable inbox/deduplication state with its local result.
- The customer status endpoint reads a local projection; it must not synchronously call Kitchen/Dispatch or query another service's database.
- For the learning repo, add a scripted fault switch to Kitchen (configured only in Development) instead of hand-editing persisted data to simulate retry.
- Tests: aggregate decision unit tests; contract serialization tests; one PostgreSQL+Rabbit integration test for outbox delivery; repeated message test; cross-tenant isolation test; Aspire smoke test that waits for health checks.

## Observability acceptance checks

- Carry one correlation id from the order HTTP request through Kitchen, Dispatch and Settlement; each context's logs identify its own tenant, message and handler without logging sensitive customer details.
- Show the difference between a healthy HTTP endpoint and a healthy Rabbit listener: a running API is not proof that order fulfillment is progressing.
- When demonstrating CritterWatch, confirm supported views against its installed version; otherwise show Wolverine health checks and structured logs as the no-license fallback.
- The acceptance criterion is an operator can identify which context owns a stalled order, its last completed fact, and the next queued action without querying another context's database.
- Correlation and causation should remain distinct: the order workflow shares a correlation id, while each emitted command/event can retain its immediate causal message id.
- Dashboard labels should use service/context names and tenant-safe identifiers, never raw connection strings or secrets.
- Exercise the local health/readiness endpoints before the walkthrough so dependency startup issues are separated from business-handler failures.
- Keep sample correlation values fixed per scripted walkthrough so traces are easy to follow from HTTP ingress through each consumer.
