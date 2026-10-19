# Proposal 03 — Community theatre ticketing

## Summary / elevator pitch

Build a ticketing platform for independently operated community theatres. Theatre companies are tenants; venue configuration, seating inventory, ticket sales, box-office admission and settlement remain separate bounded contexts. A reservation-to-admission story demonstrates event sourcing, competing requests, scheduled expiry, async messaging and tenant isolation without payment-provider dependencies.

**One-line demo:** reserve two seats for a tenant theatre, confirm the sale, scan tickets at the door, and inspect the full lifecycle plus a deliberate seat-conflict/retry in CritterWatch.

## Why this teaches the Critter Stack

- Seat availability introduces a concrete concurrency problem that makes optimistic concurrency/event stream versions meaningful.
- Reservation expiry is an intuitive scheduled-message and saga example.
- A sales process spans autonomous contexts: Inventory owns seat truth; Sales owns reservation and order; Admission owns scan outcomes; Settlement owns theatre payout.
- Theatre-company tenancy is naturally visible in URLs and data isolation tests.
- Event streams produce a clear audit trail and projections provide useful seat maps and show-level sales dashboards.

## Bounded contexts (4)

Run each context as its own service with an independently configured Marten store and PostgreSQL database. A shared local PostgreSQL server under Aspire is infrastructure convenience only; no context queries or writes another context's database.

| Context / service | Responsibility and owned data | Marten/Postgres boundary |
|---|---|---|
| **Venue** (`Venue.Api`) | Theatre configuration, halls, seat maps, performances and ticket categories. | `venue` DB/schema; `Performance` streams and seat-map documents. |
| **Inventory** (`Inventory.Service`) | Authoritative availability, temporary seat holds, expiration and allocation. | `inventory` DB/schema; `SeatAllocation` streams and availability projection. |
| **Sales** (`Sales.Api`) | Customer reservation/order, confirmation/cancellation, customer-facing order status and idempotency. | `sales` DB/schema; `TicketOrder` streams and order-status projection. |
| **Admission & Settlement** (`Admission.Service`) | Ticket issuance/scan/redemption facts and theatre settlement/payout; could split into separate contexts if scope grows. | `admission` DB/schema; `AdmissionPass` and `TheatrePayout` streams. |

The combined final context is a deliberate 4-service compromise: admission and payout share a service only in the teaching-scale version. If extending the example, split it into two services with separate stores rather than creating a shared schema.

## Context map and integration style

```mermaid
flowchart LR
  Patron[Patron / box office] -->|HTTP| S[Sales]
  S -->|HoldSeats command| I[Inventory]
  I -->|SeatsHeld / HoldRejected| S
  S -->|SeatsConfirmed command| I
  I -->|SeatsAllocated| S
  S -->|TicketsIssued request| A[Admission & Settlement]
  A -->|TicketIssued / TicketScanned| S
  S -->|OrderSold| A
  V[Venue] -->|PerformancePublished| I
  V -->|PerformancePublished| S
```

- Commands (`HoldSeats`, `ConfirmSeatHold`, `ReleaseSeatHold`, `IssueTickets`) are directed work for one owner. A command result should be an event/fact, not a mutable database response.
- Integration events (`PerformancePublished`, `SeatsHeld`, `HoldRejected`, `SeatsAllocated`, `TicketIssued`, `TicketScanned`, `OrderSold`) announce committed facts and can have multiple consumers.
- Hold is a short reservation owned by Inventory, not an in-memory lock or cross-service database transaction. Sales reacts to `SeatsHeld` and confirms the hold; timeout releases it if no confirmation arrives.
- Put wire DTOs in `Theatre.Contracts`; don't pass Marten events/aggregates across contexts. Use RabbitMQ Wolverine transport with service-owned queues and explicit bindings.
- Wolverine/Marten outbox is the local atomicity mechanism. Across services accept eventual consistency, deduplication, and compensating release/cancel commands.

## Capability coverage

| Capability | Concrete demonstration |
|---|---|
| HTTP / Wolverine.Http | `POST /tenants/{tenantId}/performances/{performanceId}/reservations`, `GET .../reservations/{id}`, and staff scan endpoint. Implement endpoint handlers and map via `MapWolverineEndpoints()`. |
| Messaging | Sales sends `HoldSeats`; Inventory replies with published `SeatsHeld` or `HoldRejected`; confirmation yields `SeatsAllocated`, ticket issuance and scans. |
| Multi-tenancy | Theatre company tenant scopes performances, seat inventory, reservations, and payout reports. Two theatres can reuse seat labels without collisions. |
| Event sourcing | Inventory `SeatAllocation` streams preserve holds/confirmations/releases; Sales `TicketOrder` records reservation, confirmation, cancellation and ticket issuance. |
| CritterWatch | Wolverine’s [health-check guide](https://wolverinefx.net/guide/health-checks.html) documents broker/listener probes for interactive monitors such as CritterWatch. The JasperFx [Fleet.RabbitMq service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) registers `Wolverine.CritterWatch` and calls `opts.AddCritterWatchMonitoring("rabbitmq://queue/critterwatch".ToUri(), "rabbitmq://queue/<service_queue>".ToUri()).EnableEventStoreExplorer = true;` (the service listens on its own queue). The separate console uses `CritterWatch` + `WolverineFx.RabbitMQ`, `builder.AddCritterWatch(...)`, and `app.UseCritterWatch()` ([project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj), [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs)). Read-only monitoring is free; admin operations and MCP need a commercial license ([access/licensing](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)). |
| Aspire | AppHost starts PostgreSQL, RabbitMQ and the four services; one command `dotnet run --project src/Theatre.AppHost` launches the demo stack (with local container runtime installed). |
| Sagas / process managers (optional) | Sales-owned `ReservationProcess` coordinates hold → confirmation → ticket issuance; on rejection/expiry it records cancellation and tells Inventory to release. |
| Scheduled messages (optional) | Schedule `ExpireSeatHold` for e.g. 8 minutes after hold; confirmation supersedes the expiry. Use Wolverine’s documented `IMessageBus.ScheduleAsync(message, dueTime)` API ([Wolverine guide](https://wolverinefx.net/llms-full.txt)); **⚠️ Verify** durable-storage configuration and cancellation semantics for the pinned version before relying on timer cancellation. |
| Durable outbox/inbox | Store `TicketOrder` reservation plus `HoldSeats` outgoing work atomically; Inventory deduplicates command delivery and persists hold before emitting result. |
| Projections / async daemon | Inventory asynchronous seat-map projection and Sales show-level sales summary; rebuild projection from stream as an explicit demo action. |
| Error handling / retries / dead letters | Simulate Rabbit outage during hold or a handler exception during ticket issuance; demonstrate configured retries and dead-letter inspection. Wolverine RabbitMQ uses native dead-letter exchanges by default: it declares `wolverine-dead-letter-queue` and adds `x-dead-letter-exchange` to non-system queues (native handling is bypassed for `Buffered`/`Durable` endpoints). The [JasperFx service sample](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) explicitly disables native dead-lettering and routes handler failures with `.MoveToErrorQueue()` ([handler](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripMessageHandler.cs)); choose the policy deliberately. See [RabbitMQ dead-letter docs](https://wolverinefx.net/guide/messaging/transports/rabbitmq/deadletterqueues.html) and CritterWatch’s [Dead Letters UI](https://critterwatch.jasperfx.net/ui/dead-letters). Dead-letter replay is an administrative action and requires a commercial CritterWatch license. |
| Idempotency | HTTP `Idempotency-Key` prevents duplicate purchase on retry; Inventory enforces one active hold/allocation per `(tenant, performance, seat)` and scan id dedupe prevents repeated redemption. |

## Tenancy model and propagation

Use Marten conjoined tenancy per context database. Configure documents with `opts.Schema.For<T>().MultiTenanted()` (or `opts.Policies.AllDocumentsAreMultiTenanted()`) and event streams separately with `opts.Events.TenancyStyle = TenancyStyle.Conjoined`; scope sessions to the verified theatre id. See [Marten document tenancy](https://martendb.io/documents/multi-tenancy.html) and [event tenancy](https://martendb.io/events/multitenancy.html). Database-per-theatre remains an isolation option with greater provisioning/migration complexity.

- HTTP route tenant id must be matched to the authenticated theatre staff/patron authorization scope before opening the tenant-aware session. A URL is not proof of tenant access.
- Add an explicit tenant id to every Rabbit integration contract. Populate `Envelope.TenantId` / outgoing `IMessageBus.TenantId` from authorized request data or the persisted order, then validate `IMessageContext.TenantId` at the consumer before opening Marten sessions. These Wolverine tenant context members are documented in the LLM guide.
- Ticket scans validate theatre/performance and tenant association against Admission-owned data; do not trust a client-supplied `TenantId` or ticket id in isolation.
- Preserve tenant id as an explicit, validated contract field regardless of envelope metadata.

## Key event streams, aggregates, and sample events

| Aggregate / stream | Representative events |
|---|---|
| `Performance` (`PerformanceId`) | `PerformanceCreated`, `SeatMapAssigned`, `TicketCategoriesSet`, `PerformancePublished`, `PerformanceCancelled` |
| `SeatAllocation` (`PerformanceId` or seat key) | `SeatHoldRequested`, `SeatHeld`, `SeatHoldExpired`, `SeatHoldConfirmed`, `SeatReleased`, `SeatSold` |
| `TicketOrder` (`OrderId`) | `ReservationStarted`, `SeatsHeld`, `HoldRejected`, `ReservationConfirmed`, `OrderCancelled`, `TicketIssued`, `RefundRecorded` |
| `AdmissionPass` (`TicketId`) | `PassIssued`, `ScanAttempted`, `PassAdmitted`, `DuplicateScanRejected`, `PassVoided` |
| `TheatrePayout` (`PayoutId`) | `OrderSold`, `CommissionCalculated`, `PayoutCreated`, `PayoutReleased`, `PayoutReconciled` |

Use Wolverine's aggregate handler workflow for decisions such as confirming/releasing a hold or appending `SeatSold`; event contents capture tenant, performance and hold identity, but avoid personally identifying customer detail in event payloads. A single stream per seat simplifies contention but may complicate multi-seat atomicity: choose a `SeatHold` aggregate for one hold and enforce inventory uniqueness in the Inventory transaction.

## Demo scenarios / walkthroughs

1. **Reservation happy path:** publish a performance, request two seats via HTTP, and inspect Sales' `ReservationStarted`. CritterWatch shows `HoldSeats` delivery, Inventory appending `SeatHeld`, Sales confirming and `SeatsAllocated`, then Admission issuing passes. Query reservation and seat map projections as they catch up.
2. **Seat contention:** two clients request the same seat nearly concurrently. One succeeds and one receives `HoldRejected` or a conflict response after Inventory's concurrency check. Show stream version/concurrency handling, no double sale, and the event/queue path in CritterWatch.
3. **Expiry, retry and isolation:** don't confirm a hold; inspect scheduled expiration and resulting `SeatReleased`. Retry the HTTP request with the same idempotency key and verify no duplicate order. Then try the same seat label in a second theatre tenant and verify its independent inventory and event stream.

## Proposed solution layout

```text
src/
  Theatre.AppHost/
  Theatre.CritterWatchConsole/  # ASP.NET Core CritterWatch host with its own store
  Theatre.ServiceDefaults/
  Theatre.Contracts/                # versioned integration messages only
  Theatre.Venue.Api/                # Wolverine.Http + Marten
  Theatre.Inventory.Service/        # hold and seat-allocation ownership
  Theatre.Sales.Api/                # HTTP orders + reservation process manager
  Theatre.Admission.Service/        # pass issuance/scanning + demo settlement
 tests/
  Theatre.Contracts.Tests/
  Theatre.Inventory.Tests/          # concurrency / idempotency
  Theatre.IntegrationTests/         # Aspire, Rabbit, Postgres, tenant boundaries
```

No shared store/repository abstraction should hide ownership. Venue publishes a versioned performance snapshot; Inventory/Sales store only the fields they need. If Admission/Settlement grows, make the split an explicit service/database boundary.

## Aspire resource topology

```mermaid
flowchart TB
  AH[Theatre AppHost] --> PG[(PostgreSQL server)]
  PG --> VDB[(venue DB)]
  PG --> IDB[(inventory DB)]
  PG --> SDB[(sales DB)]
  PG --> ADB[(admission DB)]
  AH --> MQ[(RabbitMQ)]
  AH --> V[Venue.Api]
  AH --> I[Inventory.Service]
  AH --> S[Sales.Api]
  AH --> A[Admission.Service]
  Patron[Demo patron/box-office client] --> S
  V <--> MQ
  I <--> MQ
  S <--> MQ
  A <--> MQ
  AH --> CW[CritterWatchConsole]
  PG --> CWDB[(critterwatch console DB)]
  CW <--> MQ
```

The official [PostgreSQL](https://aspire.dev/integrations/databases/postgres/postgres-host/) and [RabbitMQ](https://aspire.dev/integrations/messaging/rabbitmq/rabbitmq-host/) integrations use `Aspire.Hosting.PostgreSQL` / `Aspire.Hosting.RabbitMQ` and `AddPostgres()` / `AddRabbitMQ()`. The [JasperFx AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs) creates a separate `critterwatch` database and adds `Projects.CritterWatchConsole` as a normal project, with Postgres/RabbitMQ references, readiness waits and external HTTP endpoints; see its [AppHost project file](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/AppHost.csproj). This is project hosting, not a special CritterWatch resource API. The sample optionally propagates `JASPERFX__LICENSEKEY` to monitored services; without it, services still start/register but paid operator actions remain gated.

## Risks, trade-offs, complexity

- **Medium complexity.** Four services and reservation coordination are manageable, although concurrent holds and timeout/cancel races need careful tests.
- Multi-seat holds raise atomicity choices. Define whether the whole reservation succeeds or may be partially held; for v1, reserve one seat per hold aggregate and compensate any partial set.
- A projection is eventually consistent; distinguish authoritative Inventory response from seat-map read-model freshness.
- Ticket delivery, QR-code security, refunds, real payment processing and venue hardware are out of scope; avoid implying production-ready admission security.
- Combined Admission/Settlement is a deliberate scope compromise and should not become a shared-database precedent.
- CritterWatch’s official quick start shows a locally hosted ASP.NET Core console and Aspire-hosted setup. Read-only monitoring is free; administrative operations and MCP require a commercial license, and a trial license is available ([quick start](https://critterwatch.jasperfx.net/guide/quickstart), [plans](https://jasperfx.net/our-products/#critterwatch-plans)). Keep the ordinary stack usable without the console.

## API / documentation notes

Brad's [Wolverine LLM-full guide](https://wolverinefx.net/llms-full.txt) is authoritative for Wolverine names. It confirms `.IntegrateWithWolverine()`, `UseRabbitMq(...).AutoProvision()`, `MapWolverineEndpoints()`, envelope tenant propagation and the `[AggregateHandler]` / `[WriteAggregate]` workflows; newer provider-agnostic model attributes are preferred where supported. Pin compatible versions; `AutoProvision()` belongs only in local development. See [Marten multi-tenancy](https://martendb.io/documents/multi-tenancy.html) and [event sourcing](https://martendb.io/events/). For concrete package and registration patterns, see the JasperFx [monitored service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripService.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs), the [console project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs), and [AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs). The NuGet package pins are in [Directory.Packages.props](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Directory.Packages.props); read-only mode is free, while administrative actions/MCP require a commercial license ([official overview](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)).

## Vertical-slice implementation sketch

Start with one seat, one theatre and a single reservation rather than a complete seat map UI:

1. Venue publishes a performance snapshot to Inventory and Sales.
2. Sales accepts `ReserveSeats`, appends `ReservationStarted`, and sends `HoldSeats` to Inventory.
3. Inventory makes the authoritative concurrency decision and returns a published `SeatsHeld` or `HoldRejected` fact.
4. Sales confirms or compensates; only after this sequence works should scheduled expiry and Admission be added.

Illustrative Wolverine/Marten setup for Sales (API signatures are version-sensitive and need validation):

```csharp
builder.Host.UseWolverine(opts =>
{
    opts.UseRabbitMq(builder.Configuration.GetConnectionString("messaging")!).AutoProvision(); // Development only
    opts.Services.AddMarten(m =>
    {
        m.Connection(builder.Configuration.GetConnectionString("sales")!);
        // Configure conjoined tenant streams/documents and projections here.
    }).IntegrateWithWolverine();
    opts.Policies.AutoApplyTransactions();
});

var app = builder.Build();
app.MapWolverineEndpoints();
app.Run();
```

For a command that changes one stream, Wolverine's aggregate handler workflow can load the Marten aggregate, append returned events and commit in middleware. Use `[WriteAggregate]` / `[AggregateHandler]` only where the handler actually appends stream events; use a separate normal message handler for commands whose return values are cascading messages. The authoritative guide confirms `UseRabbitMq(connectionString).AutoProvision()`, `.IntegrateWithWolverine()` and `MapWolverineEndpoints()`; `AutoProvision()` is local-development setup. **⚠️ Verify** the selected version’s attribute namespace and scheduler cancellation/storage configuration.

## Contract and concurrency guardrails

- Inventory is the only authority on seat availability. Sales' local projection is a read cache and can lag; a `SeatsHeld` response, not a displayed green seat, decides reservation success.
- Define hold expiry as an idempotent command keyed by hold id and generation/version. A stale expiry message must not release a subsequently confirmed seat.
- For a multi-seat order, specify all-or-nothing versus partial reservation. Keep v1 simple: one hold command carries the requested seat set and Inventory appends a single decision event only after validating all seats.
- A repeated `ScanAttempted` with the same scanner transaction id cannot create a second admission. A genuinely separate scan is a business event that may be rejected as duplicate entry.
- Automated checks: contention test with parallel requests; stale expiry after confirmation; duplicate message; same seat label across two tenants; delayed projection visibility; Rabbit restart/outbox recovery.
- Seed fictional theatre/performance fixtures in each service through its own startup/demo data mechanism; never populate one context by directly modifying another context's database.

## Observability acceptance checks

- Carry reservation id, theatre tenant id, performance id and correlation id across Sales and Inventory; don't log patron identity beyond a synthetic demo id.
- Surface the winning hold and rejected competing request as separate message outcomes; the queue being connected does not imply a seat was allocated.
- Confirm CritterWatch's supported views for the installed commercial version; health endpoints and structured logs remain the fallback when the monitor is unavailable.
- An operator should locate the stream/hold that owns a seat, see whether an expiry is pending, and identify the current handler/queue without inspecting another service's database.
- Correlation and causation should remain distinct: the reservation process spans hold, confirmation and ticket issuance messages.
- Dashboard labels should use service/context names and opaque tenant ids, never patron data or broker credentials.
- Check service readiness before simultaneous requests so dependency startup is not confused with the intentionally induced seat contention.
