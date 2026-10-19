# Proposal 02 — Cold-chain logistics network

## Summary / elevator pitch

Model a regional cold-chain carrier moving temperature-sensitive goods from shipper to receiver. Shippers are tenants; shipments progress through booking, dispatch, sensor monitoring, and proof-of-delivery. A shipment stream records the business timeline while RabbitMQ carries independent facts and work requests among service-owned databases.

**One-line demo:** book a refrigerated shipment, assign a truck, simulate a temperature excursion, reroute to inspection, and watch delivery plus an auditable compliance record.

## Why this teaches the Critter Stack

- A shipment is an intuitive event-sourced aggregate with a long, explainable timeline.
- Sensor and carrier updates are asynchronous, bursty and occasionally duplicated/out of order: a realistic setting for durable messaging, idempotency, retry and projections.
- Tenants (shippers) have strongly scoped operational and compliance data. The model forces an explicit choice about where tenant identity is resolved and propagated.
- Bounded contexts naturally own booking, fleet operations, compliance, and billing. No service needs another service's PostgreSQL schema.
- An operations scenario clearly shows delayed work, process-manager state, and the difference between a published fact and a directed command.

## Bounded contexts (4)

Each is its own service and Marten store; use separate PostgreSQL databases on one Aspire-managed local PostgreSQL server. Integration contracts are the only cross-context data boundary.

| Context / service | Responsibility and owned data | Marten/Postgres boundary |
|---|---|---|
| **Booking** (`Booking.Api`) | Shipper's shipment request, cargo/temperature requirements, routing promise, customer-facing status. | `booking` DB/schema; `Shipment` stream, shipment view and booking idempotency. |
| **Fleet Operations** (`Fleet.Service`) | Vehicle/driver availability, dispatch assignment, pickup, route and delivery handoff. | `fleet` DB/schema; `RouteAssignment`/`VehicleShift` streams and availability projection. |
| **Compliance** (`Compliance.Service`) | Sensor readings, excursion detection, quarantine/release decisions, chain-of-custody evidence. | `compliance` DB/schema; `ColdChainCase` stream and excursion projection. |
| **Billing** (`Billing.Service`) | Rate calculation, invoice lifecycle, accessorial charges and account balance. | `billing` DB/schema; `FreightInvoice` streams and invoice aging projection. |

Shipper owns shipment instructions and access to its shipment history; Fleet owns operational assignment; Compliance owns the authoritative readings and disposition; Billing owns charges and invoices. Do not let Billing or Booking mutate another context's facts.

## Context map and integration style

```mermaid
flowchart LR
  Shipper[Shipper client] -->|HTTP| B[Booking]
  B -->|ShipmentBooked| F[Fleet Operations]
  F -->|PickupConfirmed / DeliveryConfirmed| C[Compliance]
  F -->|DeliveryConfirmed| B
  C -->|ExcursionDetected / CargoReleased| B
  C -->|ExcursionDetected / CargoReleased| F
  B -->|ShipmentRated| I[Billing]
  F -->|AccessorialChargeProposed| I
  I -->|InvoiceIssued| B
```

- `ShipmentBooked`, `PickupConfirmed`, `DeliveryConfirmed`, `ExcursionDetected`, `CargoReleased`, and `InvoiceIssued` are published integration facts. A fact can have Booking, Fleet or customer notifications as independent subscribers.
- `AssignVehicle`, `QuarantineShipment`, and `ReinspectCargo` are receiver-directed commands. Commands are not broadcast or treated as historical integration facts.
- Put versioned DTOs in `ColdChain.Contracts`; contracts include stable shipper/tenant id, shipment id, occurrence time, correlation id, and source/sequence for sensor updates. Keep raw high-volume telemetry out of the general event bus; publish normalized threshold/excursion facts.
- Configure Wolverine RabbitMQ transport with explicit ownership of each consumer queue/binding. Persist producer outgoing work transactionally with the producer's Marten commit; consumer inbox plus business idempotency protects local effects. No cross-service ACID transaction.

## Capability coverage

| Capability | Concrete demonstration |
|---|---|
| HTTP / Wolverine.Http | `POST /tenants/{tenantId}/shipments`, `GET /tenants/{tenantId}/shipments/{id}`, and a carrier-only excursion disposition endpoint. Use Wolverine endpoint handlers and `MapWolverineEndpoints()`. |
| Messaging | Booking `ShipmentBooked` to Fleet; Fleet publishes pickup/delivery facts; Compliance emits `ExcursionDetected` and `CargoReleased`; Billing consumes rated facts. |
| Multi-tenancy | Shipper tenant scopes booking and compliance-visible shipment records; Fleet and Billing preserve tenant association in their owned records. |
| Event sourcing | `Shipment` stream records booking, pickup, exception, release and delivery milestones; `ColdChainCase` records readings and auditable disposition decisions. |
| CritterWatch | Wolverine’s [health-check guide](https://wolverinefx.net/guide/health-checks.html) documents broker/listener probes for interactive monitors such as CritterWatch. The JasperFx [Fleet.RabbitMq service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) registers `Wolverine.CritterWatch` and calls `opts.AddCritterWatchMonitoring("rabbitmq://queue/critterwatch".ToUri(), "rabbitmq://queue/<service_queue>".ToUri()).EnableEventStoreExplorer = true;` (the service listens on its own queue). The separate console uses `CritterWatch` + `WolverineFx.RabbitMQ`, `builder.AddCritterWatch(...)`, and `app.UseCritterWatch()` ([project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj), [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs)). Read-only monitoring is free; admin operations and MCP need a commercial license ([access/licensing](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)). |
| Aspire | AppHost runs PostgreSQL, RabbitMQ and four service projects; one command is `dotnet run --project src/ColdChain.AppHost` (requires .NET/Aspire and a local container runtime). |
| Sagas / process managers (optional) | Booking-owned `ShipmentLifecycle` process manager waits for pickup/delivery, manages inspection timeout, and sends `QuarantineShipment`/rebooking commands. State stays in Booking's DB. |
| Scheduled messages (optional) | Schedule an `InspectionDeadline`/`DeliverySlaExpired` check with Wolverine’s documented `IMessageBus.ScheduleAsync(message, dueTime)` API ([Wolverine guide](https://wolverinefx.net/llms-full.txt)); **⚠️ Verify** durable-storage configuration and cancellation semantics for the pinned version before relying on timer cancellation. |
| Durable outbox/inbox | Commit `ShipmentBooked` with its Rabbit publish; persist consumer inbox/idempotency with Fleet's assignment. Demonstrate message remains durable while Fleet is stopped. |
| Projections / async daemon | Compliance async projection computes excursion summary, max/min values and release status; Booking projection is a fast customer shipment timeline. Each projection reads only its context's events. |
| Error handling / retries / dead letters | Force malformed sensor normalization or transient Fleet outage; transient errors follow configured retry policy, and invalid records can be inspected in the dead-letter queue. Wolverine RabbitMQ uses native dead-letter exchanges by default: it declares `wolverine-dead-letter-queue` and adds `x-dead-letter-exchange` to non-system queues (native handling is bypassed for `Buffered`/`Durable` endpoints). The [JasperFx service sample](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) explicitly disables native dead-lettering and routes handler failures with `.MoveToErrorQueue()` ([handler](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripMessageHandler.cs)); choose the policy deliberately. See [RabbitMQ dead-letter docs](https://wolverinefx.net/guide/messaging/transports/rabbitmq/deadletterqueues.html) and CritterWatch’s [Dead Letters UI](https://critterwatch.jasperfx.net/ui/dead-letters). |
| Idempotency | Deduplicate sensor batches using `(tenant, device, sequence)` and commands/messages by stable message id; late readings are retained but do not reopen a released case without an explicit new decision. |

## Tenancy model and propagation

Use Marten conjoined multi-tenancy in each service-owned database: configure documents with `opts.Schema.For<T>().MultiTenanted()` (or `opts.Policies.AllDocumentsAreMultiTenanted()`) and event streams separately with `opts.Events.TenancyStyle = TenancyStyle.Conjoined`; scope sessions to the verified shipper id. See [Marten document tenancy](https://martendb.io/documents/multi-tenancy.html) and [event tenancy](https://martendb.io/events/multitenancy.html). Database-per-tenant is a reasonable later option for regulated shippers but multiplies connection and migration operations.

- Resolve `/tenants/{tenantId}` against authenticated shipper identity/authorization before constructing a tenant-aware Marten session; do not allow a client-provided tenant value to override claims.
- Include `TenantId` in every integration DTO and set `Envelope.TenantId` / outgoing `IMessageBus.TenantId` from the same verified principal or persisted shipment. On Rabbit receipt, validate `IMessageContext.TenantId` before accessing the store. These Wolverine APIs and message propagation are documented in the LLM guide.
- Sensor gateway events are authenticated to a registered device/shipper pair; never accept a free tenant id from sensor payload alone.
- Keep the explicit contract field as the authoritative business key and validate it against envelope tenancy; no untrusted tenant value may select a Marten session.

## Key event streams, aggregates, sample events

| Stream / aggregate | Representative events |
|---|---|
| `Shipment` (`ShipmentId`) | `ShipmentRequested`, `ShipmentBooked`, `CargoPickedUp`, `TemperatureExcursionReported`, `InspectionRequested`, `CargoReleased`, `DeliveryConfirmed`, `ShipmentCancelled` |
| `RouteAssignment` (`ShipmentId` or assignment id) | `VehicleAssigned`, `DriverAccepted`, `RouteChanged`, `PickupConfirmed`, `DeliveryConfirmed`, `AssignmentFailed` |
| `ColdChainCase` (`ShipmentId`) | `SensorReadingRecorded`, `ExcursionDetected`, `CargoQuarantined`, `InspectionCompleted`, `CargoReleased`, `CargoRejected` |
| `FreightInvoice` (`InvoiceId`) | `ShipmentRated`, `AccessorialAdded`, `InvoiceIssued`, `InvoicePaid`, `InvoiceDisputed`, `CreditIssued` |

A normalized sensor event includes device id, monotonically increasing sequence, event time, temperature, unit, shipment id and tenant id. Avoid adding unbounded raw readings to one ever-growing aggregate; a dedicated high-volume storage/retention policy is a production extension, not a v1 requirement.

## Demo scenarios / walkthroughs

1. **Normal shipment:** submit a shipment by HTTP. Inspect Booking's `ShipmentRequested` and `ShipmentBooked`, then CritterWatch shows Fleet consuming `ShipmentBooked` and publishing `VehicleAssigned`. Simulate pickup and delivery; the customer endpoint moves through a projection and Billing issues an invoice.
2. **Temperature excursion:** inject a normalized out-of-range reading. Compliance appends `ExcursionDetected`, sends quarantine work to Fleet, and notifies Booking. Show each service's own event timeline and the corresponding queue/outbox activity in CritterWatch. Release cargo after inspection and complete delivery.
3. **Outage, replay and tenant isolation:** stop Fleet, create a shipment for `shipper-red`, and observe durable queued work. Restart Fleet and show one assignment despite duplicate delivery. Query the same shipment id under `shipper-blue` and verify no record is returned. Route a test invalid sensor message to the quarantine/dead-letter path.

## Proposed solution layout

```text
src/
  ColdChain.AppHost/
  ColdChain.CritterWatchConsole/  # ASP.NET Core CritterWatch host with its own store
  ColdChain.ServiceDefaults/
  ColdChain.Contracts/             # stable, versioned integration DTOs only
  ColdChain.Booking.Api/           # Wolverine.Http + Marten
  ColdChain.Fleet.Service/
  ColdChain.Compliance.Service/
  ColdChain.Billing.Service/
tests/
  ColdChain.Contracts.Tests/
  ColdChain.Booking.Tests/
  ColdChain.IntegrationTests/      # tenant, Rabbit, outbox and projection flows
```

Keep sensor simulation as a small test/demo client or Aspire-launched worker, not a fifth domain service. `ServiceDefaults` supplies health/telemetry conventions, not shared persistence or domain policy. Integration tests should assert eventual outcomes and idempotency rather than rely on cross-database transactions.

## Aspire resource topology

```mermaid
flowchart TB
  AH[ColdChain AppHost] --> PG[(PostgreSQL)]
  PG --> BDB[(booking DB)]
  PG --> FDB[(fleet DB)]
  PG --> CDB[(compliance DB)]
  PG --> IDB[(billing DB)]
  AH --> MQ[(RabbitMQ)]
  AH --> B[Booking.Api]
  AH --> F[Fleet.Service]
  AH --> C[Compliance.Service]
  AH --> I[Billing.Service]
  Sensor[Sensor simulator] --> MQ
  B <--> MQ
  F <--> MQ
  C <--> MQ
  I <--> MQ
  AH --> CW[CritterWatchConsole]
  PG --> CWDB[(critterwatch console DB)]
  CW <--> MQ
```

The official [PostgreSQL](https://aspire.dev/integrations/databases/postgres/postgres-host/) and [RabbitMQ](https://aspire.dev/integrations/messaging/rabbitmq/rabbitmq-host/) integrations use `Aspire.Hosting.PostgreSQL` / `Aspire.Hosting.RabbitMQ` and `AddPostgres()` / `AddRabbitMQ()`. The [JasperFx AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs) creates a separate `critterwatch` database and adds `Projects.CritterWatchConsole` as a normal project, with Postgres/RabbitMQ references, readiness waits and external HTTP endpoints; see its [AppHost project file](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/AppHost.csproj). This is project hosting, not a special CritterWatch resource API. The sample optionally propagates `JASPERFX__LICENSEKEY` to monitored services; without it, services still start/register but paid operator actions remain gated.

## Risks, trade-offs, complexity

- **High complexity.** Sensor sequencing, late/out-of-order readings, compliance decisions and four contexts make this the richest but least beginner-friendly option.
- Don't promise exactly-once delivery: provide deduplication, ordered business sequence checks and replay-safe consumers.
- A complete IoT scale story requires separate telemetry ingestion/storage and retention. Keep demo throughput low and publish threshold facts only.
- Compliance evidence can imply real-world regulatory requirements. State clearly that sample is educational, not a validated compliance system.
- Shipper tenant identity must be authorized, not inferred from an arbitrary sensor or message payload.
- CritterWatch’s official quick start shows a local ASP.NET Core console and Aspire-hosted setup. Read-only monitoring is free; administrative operations and MCP require a commercial license, and a trial license is available ([quick start](https://critterwatch.jasperfx.net/guide/quickstart), [plans](https://jasperfx.net/our-products/#critterwatch-plans)). Retain health endpoints/logging as a fallback.

## API / documentation notes

For Wolverine API names use Brad's authoritative [LLM-full docs](https://wolverinefx.net/llms-full.txt). The docs confirm Marten integration via `.IntegrateWithWolverine()` and describe aggregate-handler and parameter-level `[WriteAggregate]` flows; they note provider-agnostic event-sourced model attributes as the preferred newer spelling. Configure RabbitMQ with `UseRabbitMq` and HTTP endpoints through `MapWolverineEndpoints()` after verifying overloads against pinned packages. See [Marten multi-tenancy](https://martendb.io/documents/multi-tenancy.html) and [Marten event store](https://martendb.io/events/). For concrete package and registration patterns, see the JasperFx [monitored service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripService.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs), the [console project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs), and [AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs). The NuGet package pins are in [Directory.Packages.props](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Directory.Packages.props); read-only mode is free, while administrative actions/MCP require a commercial license ([official overview](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)).

## Vertical-slice implementation sketch

Implement in this sequence to keep the hard sensor concerns from blocking the basic stack example:

1. Booking accepts and persists a tenant-scoped shipment request and emits `ShipmentBooked`.
2. Fleet consumes once (idempotently), assigns a vehicle, and publishes `VehicleAssigned`.
3. Add Compliance with one normalized temperature update that crosses a configured threshold; leave raw telemetry ingestion and real sensor gateways out of scope.
4. Add Booking's process-manager response and Billing after the reliable local transaction/outbox path is demonstrated.

Illustrative service bootstrap (verify signatures against pinned versions):

```csharp
builder.Host.UseWolverine(opts =>
{
    opts.UseRabbitMq(builder.Configuration.GetConnectionString("messaging")!).AutoProvision(); // Development only
    opts.Services.AddMarten(m =>
    {
        m.Connection(builder.Configuration.GetConnectionString("booking")!);
        // Register tenant-aware streams, documents and projections here.
    }).IntegrateWithWolverine();
    opts.Policies.AutoApplyTransactions();
});

var app = builder.Build();
app.MapWolverineEndpoints();
app.Run();
```

Use a distinct database connection per service and register transport topology by the owning consumer. The authoritative guide confirms `UseRabbitMq(connectionString).AutoProvision()`, `.IntegrateWithWolverine()` and `MapWolverineEndpoints()`. `AutoProvision()` is for local development only. **⚠️ Verify** Rabbit queue/binding topology against the selected deployment; Marten tenancy APIs are confirmed: use `opts.Events.TenancyStyle = TenancyStyle.Conjoined` for streams and `MultiTenanted()`/`AllDocumentsAreMultiTenanted()` for documents ([Marten docs](https://martendb.io/events/multitenancy.html), [document tenancy](https://martendb.io/documents/multi-tenancy.html)). The code remains an architectural sketch.

## Contract, ordering, and test guardrails

- Sensor contract identity is `(tenantId, deviceId, sequence)`. A repeated sequence is harmless; a delayed earlier sequence can be recorded while a case's disposition remains governed by explicit business rules.
- Keep `OccurredAt` separate from `ReceivedAt`. Never infer event order only from wall-clock timestamps across devices.
- Only Compliance determines and publishes `ExcursionDetected`/`CargoReleased`; Booking's view can report those facts but cannot set the compliance outcome.
- A `ShipmentBooked` fact is a snapshot adequate for Fleet to act without a Booking API/database call. Keep that snapshot minimal and versioned.
- Integration tests should cover duplicate and out-of-order sensor messages, retry after a service restart, cross-tenant request rejection, and a Marten projection rebuild.
- Build a development-only sensor simulator to generate deterministic normal/excursion/recovery sequences; don't seed fake data directly into another context's database.

## Observability acceptance checks

- Include shipment id, shipper tenant id, device sequence and correlation id in structured diagnostics; distinguish sensor `OccurredAt` from service `ReceivedAt`.
- Show broker connectivity separately from listener health and queue progress. A connected Rabbit broker does not prove a stalled compliance handler is healthy.
- With CritterWatch, verify which service, broker and Marten details the current package displays; retain health endpoints and structured logs as an accessible fallback.
- The operator should be able to identify the last accepted sensor sequence, the excursion decision owner, and the service awaiting a response without cross-database access.
- Correlation and causation should remain distinct: one shipment lifecycle may span multiple commands and normalized sensor facts.
- Dashboard labels should use service/context names and opaque tenant ids, never raw connection strings or device credentials.
- Check readiness before starting the simulation so PostgreSQL/Rabbit startup delays are distinguishable from retry behavior.
- Keep sample shipment and device sequence values fixed per script to make out-of-order and duplicate delivery behavior reproducible.
