# Proposal 04 — Multi-tenant fintech money movement

## Summary / elevator pitch

Build a simulated money-movement platform used by multiple banks, credit unions, or embedded-finance clients. A client initiates a transfer through HTTP; fraud screening evaluates it; a double-entry ledger posts the approved movement; and a simulated settlement service reports rail outcomes. Each institution is a tenant, each service owns its data, and Wolverine/RabbitMQ carries commands and published facts between the bounded contexts.

**One-line demo:** a credit union client submits an idempotent transfer, Risk approves it, Ledger records balanced debit/credit postings, and the fake settlement rail acknowledges it; then replay a duplicate, reject a risky transfer, and reverse a settled one without deleting history.

**Safety boundary:** all accounts, balances, screening, and rails are fictional and local. No actual funds, bank connectivity, card data, KYC/AML provider, or production decisioning is involved.

## Why this teaches the Critter Stack

- A ledger is a natural event-sourced system: append-only postings and reversals provide an auditable explanation of state.
- A transfer is an honest distributed workflow, not one distributed transaction. Screening, ledger posting and settlement progress asynchronously and need idempotency, process state, and explicit compensation.
- Double-entry invariants make transaction boundaries, stream identity and concurrency visible. Every posted journal transaction must balance by tenant and currency; a reversal appends equal-and-opposite entries.
- Financial institutions are a meaningful tenant boundary, while two institutions can use the same account number without sharing state.
- A scripted simulator can show durable outbox/inbox, retry, scheduled settlement, projections and monitoring without external vendors or credentials.

## Bounded contexts (4)

Each context is a separately deployable service with its own Marten configuration and PostgreSQL database. Aspire may host the databases on one local PostgreSQL server, but contexts never query or write another context's database.

| Context / service | Responsibilities and owned data | Marten/Postgres boundary |
|---|---|---|
| **Transfer API** (`Transfer.Api`) | Accept transfer requests, enforce caller-scoped idempotency, expose transfer status, and own the orchestration/process state and customer-visible workflow. | `transfer` DB/schema; `Transfer` stream, process-manager state and status projection. |
| **Risk Screening** (`Risk.Service`) | Evaluate deterministic demo rules (velocity, amount threshold, blocked synthetic counterparty); own screening decisions and reason codes. | `risk` DB/schema; `ScreeningCase` streams and tenant-scoped risk-decision projection. |
| **Ledger** (`Ledger.Service`) | Own institution accounts, journal transactions, postings, holds, available-balance rules and authoritative ledger balances. | `ledger` DB/schema; `JournalTransaction` and `FundsHold` streams, account documents and balance projection. |
| **Settlement Simulator** (`Settlement.Service`) | Own simulated rail batches, cutoff windows, accepted/rejected results, reconciliation and reversal requests. | `settlement` DB/schema; `SettlementBatch`/`RailTransfer` streams and reconciliation projection. |

**Data ownership:** Transfer owns transfer intent and workflow, not balances. Risk owns its decision. Ledger alone changes booked money and enforces posting invariants. Settlement owns the simulated external-rail outcome, not the internal ledger. No raw credentials, real account numbers, or payment-provider data are stored.

## Context map and integration style

```mermaid
flowchart LR
  Client[Institution client / demo UI] -->|HTTP| T[Transfer API]
  T -->|ScreenTransfer command| R[Risk Screening]
  R -->|ScreeningApproved / ScreeningRejected| T
  T -->|PostTransfer command| L[Ledger]
  L -->|TransferPosted / PostingRejected| T
  T -->|SubmitToRail command| S[Settlement Simulator]
  S -->|RailAccepted / RailRejected| T
  S -->|SettlementConfirmed / SettlementFailed| L
  T -->|TransferStatusChanged| Client
```

- **Directed commands** (`ScreenTransfer`, `PostTransfer`, `SubmitToRail`, `ReverseTransfer`) request one responsible context to act. Commands carry stable `TenantId`, `TransferId`, idempotency identity, amount/currency and correlation metadata as required; do not treat a command as a committed fact.
- **Published integration events** (`ScreeningApproved`, `ScreeningRejected`, `TransferPosted`, `PostingRejected`, `RailAccepted`, `RailRejected`, `SettlementConfirmed`, `SettlementFailed`, `TransferReversed`) report committed outcomes and may have multiple subscribers.
- Keep internal Marten event types private to their owner. Put versioned wire contracts in `MoneyMovement.Contracts`; snapshots include only information the receiver needs and no vendor-specific secret or sensitive screening details.
- Use Wolverine RabbitMQ transport and explicitly owned queues/bindings. Producer state and outgoing messages commit through that producer's Marten/Wolverine outbox. A consumer's inbox/deduplication and local write are transactional; there is no cross-context ACID transaction.
- Risk rejection never posts ledger entries. A ledger posting is final within the ledger; subsequent failures are compensated with explicit release/reversal entries, not event deletion or a fictitious rollback across services.

## Capability coverage

| Capability | Concrete demonstration |
|---|---|
| HTTP / Wolverine.Http | `POST /tenants/{tenantId}/transfers`, `GET /tenants/{tenantId}/transfers/{transferId}`, and staff-only `POST .../{transferId}/reverse`. Use Wolverine HTTP endpoints and `MapWolverineEndpoints()`. |
| Messaging | Transfer API requests Risk screening, then Ledger posting, then the simulated rail. Outcome facts return asynchronously over RabbitMQ and update Transfer's local status. |
| Multi-tenancy | Bank/credit-union/fintech client id is the tenant for all four stores; account ids and dedupe keys are tenant-scoped. |
| Event sourcing | Transfer lifecycle and screening cases are event streams; Ledger's append-only journal transaction and funds-hold streams are the audit source for balances and reversals. |
| CritterWatch | Wolverine’s [health-check guide](https://wolverinefx.net/guide/health-checks.html) documents broker/listener probes for interactive monitors such as CritterWatch. The JasperFx [Fleet.RabbitMq service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) registers `Wolverine.CritterWatch` and calls `opts.AddCritterWatchMonitoring("rabbitmq://queue/critterwatch".ToUri(), "rabbitmq://queue/<service_queue>".ToUri()).EnableEventStoreExplorer = true;` (the service listens on its own queue). The separate console uses `CritterWatch` + `WolverineFx.RabbitMQ`, `builder.AddCritterWatch(...)`, and `app.UseCritterWatch()` ([project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj), [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs)). Read-only monitoring is free; admin operations and MCP need a commercial license ([access/licensing](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)). |
| Aspire | AppHost provisions PostgreSQL, RabbitMQ, and four services plus a deterministic fake rail/screening fixture; run with `dotnet run --project src/MoneyMovement.AppHost` and a compatible local container runtime. |
| Sagas / process managers (optional) | Transfer-owned `MoneyMovementProcess` progresses screening → posting → settlement, handles timeout, and issues compensating `ReleaseFundsHold` or `ReverseTransfer` commands. It stores only orchestration state in Transfer's database. |
| Scheduled messages (optional) | Schedule a `SubmitToRail` at the next synthetic settlement window, or an `ExpireFundsHold` before ledger posting, with Wolverine’s documented `IMessageBus.ScheduleAsync(message, dueTime)` API ([Wolverine guide](https://wolverinefx.net/llms-full.txt)). A scheduled expiry carries hold generation/version so stale timers cannot release a confirmed hold. **⚠️ Verify** durable-storage configuration and cancellation semantics for the pinned version before relying on timer cancellation. |
| Durable outbox/inbox | Commit `TransferRequested` with `ScreenTransfer`; commit ledger journal/hold state with outgoing `TransferPosted`; duplicate deliveries cannot create a second journal entry. |
| Projections / async daemon | Ledger's account balance and available-balance projections; Transfer's customer status timeline; Settlement's tenant batch reconciliation projection. Rebuild an async projection from its owning event store. |
| Error handling / retries / dead letters | Stop the fake rail or inject a transient Ledger error, observe configured retries and delayed work; send malformed contracts to a dead-letter/review path and replay only after correction. Wolverine RabbitMQ uses native dead-letter exchanges by default: it declares `wolverine-dead-letter-queue` and adds `x-dead-letter-exchange` to non-system queues (native handling is bypassed for `Buffered`/`Durable` endpoints). The [JasperFx service sample](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs) explicitly disables native dead-lettering and routes handler failures with `.MoveToErrorQueue()` ([handler](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripMessageHandler.cs)); choose the policy deliberately. See [RabbitMQ dead-letter docs](https://wolverinefx.net/guide/messaging/transports/rabbitmq/deadletterqueues.html) and CritterWatch’s [Dead Letters UI](https://critterwatch.jasperfx.net/ui/dead-letters). Dead-letter replay is an administrative action and requires a commercial CritterWatch license. |
| Idempotency | Require client `Idempotency-Key` for initiation; Ledger enforces unique `(TenantId, TransferId, posting purpose)` and each consumer handles duplicate message ids safely. A rail simulator uses its own stable submission key. |

## Tenancy model and propagation

Use Marten conjoined multi-tenancy within each service-owned database: configure documents with `opts.Schema.For<T>().MultiTenanted()` (or `opts.Policies.AllDocumentsAreMultiTenanted()`) and event streams separately with `opts.Events.TenancyStyle = TenancyStyle.Conjoined`; scope sessions to the verified institution id. See [Marten document tenancy](https://martendb.io/documents/multi-tenancy.html) and [event tenancy](https://martendb.io/events/multitenancy.html). A dedicated database per institution remains an isolation option, at higher migration, connection and operational cost.

1. HTTP route contains `tenantId`; authenticate the API client and authorize it for that institution before opening a tenant-aware Marten session. Never let a body field, URL alone, or arbitrary header select a tenant.
2. Carry `TenantId` explicitly in versioned integration contracts and set Wolverine `Envelope.TenantId` / outgoing `IMessageBus.TenantId` from the verified request or persisted transfer. The LLM guide documents the tenant id's transmission and consumer `IMessageContext.TenantId`; validate that context before tenant-scoped reads/writes.
3. Keep `TransferId`, account ids, rail submission keys and idempotency uniqueness scoped by tenant. Two institutions may legitimately have identical local account numbers.
4. Risk and Settlement can receive only synthetic identifiers and the minimum policy/routing data needed. Logs and dashboard labels use opaque tenant ids; never log credentials or sensitive customer data.

## Key event streams, aggregates, and sample events

| Aggregate / stream | Representative events |
|---|---|
| `Transfer` (`TransferId`) | `TransferRequested`, `ScreeningRequested`, `ScreeningApproved`, `ScreeningRejected`, `LedgerPostingRequested`, `TransferPosted`, `SettlementSubmitted`, `SettlementConfirmed`, `SettlementFailed`, `TransferCancelled`, `TransferReversed` |
| `ScreeningCase` (`TransferId`) | `ScreeningStarted`, `RuleMatched`, `ScreeningApproved`, `ScreeningRejected`, `ManualReviewRequested`, `ReviewCleared` |
| `JournalTransaction` (`TransferId` or journal id) | `JournalTransactionOpened`, `PostingAdded`, `JournalTransactionBalanced`, `JournalTransactionCommitted`, `JournalTransactionReversed` |
| `FundsHold` (`HoldId`) | `FundsHoldPlaced`, `FundsHoldConfirmed`, `FundsHoldReleased`, `FundsHoldExpired` |
| `SettlementBatch` (`BatchId`) | `SettlementWindowOpened`, `RailSubmissionQueued`, `RailTransferAccepted`, `RailTransferRejected`, `BatchReconciled`, `SettlementWindowClosed` |

**Double-entry invariant:** for every committed journal transaction, total debits equal total credits for the same tenant and currency; amounts are positive minor units (e.g. cents), never binary floating point. A posted transfer writes its debit and credit lines together in one Ledger-owned PostgreSQL/Marten transaction and records the balanced transaction as a single aggregate decision. The source account, destination account, currency and tenant are immutable transaction facts. Corrections append reversing postings and a new replacement transaction; they never alter or erase the original.

**Concurrency:** balance/available-funds checks must not allow concurrent debits to overdraw an account. The demo should serialize decisions per source account or use optimistic version checks with a bounded conflict retry, and include a concurrent debit test. **⚠️ Verify** selected Wolverine/Marten partitioning/locking approach before claiming account-level serialization; a projection alone is not an authorization source if it can lag.

## Demo scenarios / walkthroughs

1. **Approved transfer:** initiate a synthetic $25 transfer with an idempotency key for `harbor-credit`. Watch Transfer request screening, Risk publish approval, Ledger append a balanced debit/credit journal and project balances, then Settlement submit at the next test window. In CritterWatch, trace the correlation id and outbox/queue progression; query HTTP status and ledger entries.
2. **Reject and duplicate:** submit a rule-triggering transfer and observe Risk rejection with no Ledger journal events. Retry the approved request with the same idempotency key and replay its message: one transfer and one journal transaction remain. Attempt the same transfer id under a second institution and show isolated tenant state.
3. **Settlement failure and compensation:** force the fake rail to time out or reject after ledger posting. Observe the transfer process enter a pending/failed settlement state; retry a transient failure, or explicitly reverse the ledger transaction for a permanent failure. Verify equal-and-opposite reversal entries, original audit history, and reconciliation projection.
4. **Hold expiry / concurrency:** place a synthetic funds hold and let its scheduled expiry fire, then repeat with confirmation before expiry to show a stale timer is harmless. Optionally race two debits against a constrained account and confirm concurrency policy prevents overspending.

## Proposed solution layout

```text
src/
  MoneyMovement.AppHost/              # Aspire orchestration
  MoneyMovement.CritterWatchConsole/              # ASP.NET Core CritterWatch host with its own store
  MoneyMovement.ServiceDefaults/      # health, telemetry and shared host defaults only
  MoneyMovement.Contracts/            # versioned integration DTOs; no persistence types
  MoneyMovement.Transfer.Api/         # Wolverine.Http + transfer process manager + Marten
  MoneyMovement.Risk.Service/         # deterministic synthetic screening + Marten
  MoneyMovement.Ledger.Service/       # accounts, journal, holds + Marten event store
  MoneyMovement.Settlement.Service/   # fake rail, windows and reconciliation + Marten
  MoneyMovement.FakeRail/             # deterministic in-process or worker simulator
 tests/
  MoneyMovement.Contracts.Tests/
  MoneyMovement.Ledger.Tests/         # balance invariants, replay and concurrency
  MoneyMovement.IntegrationTests/     # Aspire, Rabbit, PostgreSQL, tenancy, outbox/inbox
```

`FakeRail` has no external connectivity and can inject deterministic success, transient failure, permanent rejection or timeout. Keep contracts separate from domain models. Each service owns projections and schema setup. Contract tests enforce compatible serialization; ledger tests assert every commit balances; integration tests assert eventual state, idempotency and tenant isolation.

## Aspire resource topology

```mermaid
flowchart TB
  AH[MoneyMovement AppHost] --> PG[(PostgreSQL server)]
  PG --> TDB[(transfer DB)]
  PG --> RDB[(risk DB)]
  PG --> LDB[(ledger DB)]
  PG --> SDB[(settlement DB)]
  AH --> MQ[(RabbitMQ)]
  AH --> T[Transfer.Api]
  AH --> R[Risk.Service]
  AH --> L[Ledger.Service]
  AH --> S[Settlement.Service]
  AH --> FR[Fake rail]
  T <--> MQ
  R <--> MQ
  L <--> MQ
  S <--> MQ
  FR --> S
  AH --> CW[CritterWatchConsole]
  PG --> CWDB[(critterwatch console DB)]
  CW <--> MQ
```

The official [PostgreSQL](https://aspire.dev/integrations/databases/postgres/postgres-host/) and [RabbitMQ](https://aspire.dev/integrations/messaging/rabbitmq/rabbitmq-host/) integrations use `Aspire.Hosting.PostgreSQL` / `Aspire.Hosting.RabbitMQ` and `AddPostgres()` / `AddRabbitMQ()`. The [JasperFx AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs) creates a separate `critterwatch` database and adds `Projects.CritterWatchConsole` as a normal project, with Postgres/RabbitMQ references, readiness waits and external HTTP endpoints; see its [AppHost project file](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/AppHost.csproj). This is project hosting, not a special CritterWatch resource API. The sample optionally propagates `JASPERFX__LICENSEKEY` to monitored services; without it, services still start/register but paid operator actions remain gated.

## Risks, trade-offs, and complexity

- **High complexity.** This is an exceptionally natural event-sourcing domain, but double-entry correctness, account concurrency and explicit compensation make it less forgiving than food delivery.
- Never claim regulatory compliance, production fraud detection, KYC/AML coverage, real settlement, or banking-grade security. The app is an educational simulation with synthetic data.
- Event sourcing does not make ledger correctness automatic. Enforce balance/currency/tenant invariants before commit and verify replay/reversal behavior; projections are derived views, not an alternate posting authority.
- A process manager cannot roll back a completed transaction in another service. Recovery must be a new command and auditable compensating ledger entry.
- Multi-currency conversion and fees complicate balancing. V1 should reject transfers where currencies differ; represent fees with explicit extra postings only if their balancing accounts are modeled.
- Holds, settlement windows, retry policy and concurrency semantics require race-condition tests. Keep the fake rail deterministic to avoid flaky walkthroughs.
- CritterWatch’s official quick start shows a locally hosted ASP.NET Core console and Aspire-hosted setup. Read-only monitoring is free; administrative operations and MCP require a commercial license, and a trial license is available ([quick start](https://critterwatch.jasperfx.net/guide/quickstart), [plans](https://jasperfx.net/our-products/#critterwatch-plans)). Keep standard health endpoints and structured logs useful without it.

## API / documentation notes

Use Brad's authoritative [Wolverine LLM-full guide](https://wolverinefx.net/llms-full.txt) for Wolverine APIs. It documents `UseRabbitMq(...).AutoProvision()` (use auto-provisioning only for local development), Marten `.IntegrateWithWolverine()`, and `MapWolverineEndpoints()`. It documents the aggregate-handler workflow and recommends newer provider-agnostic `[WriteAggregate]` / write-model attributes when supported. Wolverine envelope tenant metadata is documented as transmitted, with `Envelope.TenantId`, outgoing `IMessageBus.TenantId`, and consumer `IMessageContext.TenantId`. Pin mutually compatible package versions and verify overloads against them. For concrete package and registration patterns, see the JasperFx [monitored service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/TripService.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs), [console project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj) and [Program](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs), and [AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs). The package pins are in [Directory.Packages.props](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Directory.Packages.props); read-only monitoring is free, while admin actions/MCP are licensed ([official overview](https://critterwatch.jasperfx.net/#free-to-monitor-licensed-to-operate)). Marten tenancy options are documented below. **⚠️ Verify** Wolverine scheduler persistence/cancellation and the account-level concurrency strategy for the pinned versions.

## Vertical-slice implementation sketch

Start with one approved, same-currency transfer and no real rail:

1. Transfer API authenticates tenant and idempotency key, appends `TransferRequested`, and publishes `ScreenTransfer` through the local Marten/Wolverine outbox.
2. Risk handles the command and publishes a synthetic approval fact.
3. Transfer process state reacts to approval and commands Ledger to post; Ledger validates positive minor-unit amounts, tenant/account/currency match, and debit-credit equality before committing a single balanced journal transaction.
4. Transfer reacts to `TransferPosted` and asks Settlement's fake rail to acknowledge it.

Illustrative bootstrap (pin packages and verify the selected overloads):

```csharp
builder.Host.UseWolverine(opts =>
{
    opts.UseRabbitMq(builder.Configuration.GetConnectionString("messaging")!).AutoProvision(); // Development only
    opts.Services.AddMarten(m =>
    {
        m.Connection(builder.Configuration.GetConnectionString("ledger")!);
        // Configure tenant-aware streams, documents and projections here.
    }).IntegrateWithWolverine();
    opts.Policies.AutoApplyTransactions();
});

var app = builder.Build();
app.MapWolverineEndpoints();
app.Run();
```

The guide confirms these Wolverine/Marten integration idioms; configure documents with `MultiTenanted()` (or `AllDocumentsAreMultiTenanted()`) and event streams with `TenancyStyle.Conjoined`. Adopt the sample’s `Wolverine.CritterWatch` service package, two-URI `AddCritterWatchMonitoring(...)` registration, and separate `CritterWatch` console project; links above show exact code. Rabbit topology and scheduler persistence/cancellation remain implementation choices to validate against pinned versions. Configure each service with its own database connection. Use `AutoProvision()` only for local development; production-like deployments should provision topology deliberately.

## Contract and operational guardrails

- Contract event names are past-tense outcomes; commands are imperative. Add `ContractVersion` and evolve contracts additively; never expose private ledger event CLR types as integration DTOs.
- Idempotency uniqueness is scoped to tenant and caller key. Ledger must independently enforce one posting per transfer purpose even when the Transfer API dedupes requests.
- Commit both sides of a journal entry atomically and reject unbalanced, mixed-currency, cross-tenant, zero, negative or floating-point postings. A reversal references the immutable original transaction and appends balanced counter-postings.
- Process state records the exact step and last outcome. Retry transient failures with bounded policy; a permanent failure after posting enters a reconciliation/compensation path, never deletes the posting.
- Give the simulator scripted outcomes and fixed correlation ids, so retries, duplicate deliveries, scheduled expiry and reversal are reproducible.
- Acceptance tests: event replay produces the same ledger balance; debit equals credit per committed journal; duplicate HTTP/message submissions create one posting; concurrent debits obey the chosen serialization/version policy; tenant account collisions remain isolated; hold expiry cannot undo confirmation; reversal leaves original history intact.
