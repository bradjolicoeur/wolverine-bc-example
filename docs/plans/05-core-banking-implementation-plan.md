# Core Banking Example — Implementation Plan

**Source:** [Proposal 05 — Multi-tenant core banking system of record](../proposals/05-core-banking.md)  
**Status:** Proposed roadmap; pin framework/package versions and resolve verification items before implementation.  
**Target:** A synthetic, local-only bank core demonstrating Wolverine, Marten, RabbitMQ, CritterWatch and .NET Aspire.

## Goals

- Build a runnable, service-oriented core-banking system of record for fictional banks: Party & Onboarding, Product Catalog, Deposit Accounts, Interest & Fees, and General Ledger & Statements.
- Demonstrate HTTP endpoints, cross-context RabbitMQ messaging, tenant isolation with database-per-bank, and Marten event sourcing.
- Preserve auditable customer/account/product/period histories; support product version snapshots and balance-as-of queries.
- Demonstrate end-of-day accrual and month-end capitalization/close as restartable, idempotent workflows.
- Deliver an Aspire AppHost that starts the demo dependencies, services and dedicated CritterWatch console through one local entry command.
- Teach correct local atomicity and eventual consistency: durable Wolverine inbox/outbox per service, no shared business database or distributed transaction.

## Scope and non-goals

**In scope:** fictional deposits and account lifecycle; synthetic KYC decision; effective-dated product terms; simulated transaction posting, holds, interest, fees and GL; read models/statements; demo tenants; retry/error queues; event replay and testable batch processing.

**Out of scope:** actual banking/payment rails, real customer/PII, production KYC/AML or sanctions services, real interest/legal accounting advice, card data, production authorization/compliance, multi-region HA, operational tenant self-service, currency conversion, and claims of regulatory compliance. All fixtures and deterministic decisions must be visibly synthetic.

## Assumptions and constraints

- Proposal 05 remains the architecture source of truth: five bounded contexts, with one database per context per bank tenant. Provision every business database before Marten's static tenant mappings are registered. Use one PostgreSQL server locally and start with one fictional bank.
- `CoreBanking.Contracts` contains versioned integration DTOs only. No service references another service's persistence/domain project.
- Every Wolverine service uses `Durability.Mode = DurabilityMode.Balanced`, `Policies.AutoApplyTransactions()`, Marten `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = ...)`, `AddResourceSetupOnStartup()`, and durable inbox/outbox. The master connection is a per-service coordination database shared by replicas of that service; startup setup initializes Wolverine storage across its configured tenant databases. `AutoProvision()` is Development-only. Set unique `ServiceName`, shared CritterWatch control queue URI, and service-specific queue URI.
- For this project, follow Fleet.RabbitMq by disabling Rabbit-native DLX and using Wolverine error queues; validate the policy against the selected endpoint durability modes and pinned transport configuration. This is a deliberate application choice, not a universal DLX limitation.
- CritterWatch uses `Wolverine.CritterWatch` 1.0.1 in monitored services; a distinct `CoreBanking.CritterWatchConsole` uses `CritterWatch` and `WolverineFx.RabbitMQ`, its own PostgreSQL database, shared control queue and `app.UseCritterWatch()`. Set `EnableEventStoreExplorer` where appropriate. `JASPERFX__LICENSEKEY` is optional and only for licensed operator actions; never commit it.
- Aspire uses verified `AddPostgres()`, `AddDatabase()`, `AddRabbitMQ()`, `WithReference()` and `WaitFor()` patterns for PostgreSQL, RabbitMQ, console and service projects. Aspire resources supply connections but do not create Marten tenant-to-database mappings. No dedicated CritterWatch resource API is assumed.
- Tests use synthetic identities, accounts, and amounts only. A fail switch is Development/test-only.

## Pinned-version checklist (resolve before E0 exits)

| Component | Pin/check |
|---|---|
| .NET SDK | Select a supported SDK from the chosen Wolverine/Marten/Aspire compatibility matrix; pin exact feature band in `global.json`. **⚠️ Verify** currently supported SDK/runtime at implementation start. |
| Wolverine core / WolverineFx.RabbitMQ | Pin a mutually compatible stable version; confirm Balanced durability, Rabbit endpoint setup, error-queue policies and tracked-session APIs in that version. |
| Wolverine.Http | Pin to the matching Wolverine family version; verify endpoint discovery and `MapWolverineEndpoints()` setup. |
| Marten | Pin a compatible version; use `MultiTenantedDatabases(...).AddSingleTenantDatabase(connectionString, tenantId)` only after databases exist; verify `FetchStreamAsync(..., timestamp: ...)`, `AggregateStreamAsync<T>(..., timestamp: ...)`, async daemon and `ProjectionLifecycle.Async`. |
| Aspire | Pin `Aspire.Hosting.AppHost`, `Aspire.Hosting.PostgreSQL`, `Aspire.Hosting.RabbitMQ`, and testing packages. Fleet.RabbitMq verifies `AddPostgres()`, `AddDatabase()`, `AddRabbitMQ()`, `WithReference()` and `WaitFor()`; verify package compatibility and connection wiring. |
| CritterWatch service package | `Wolverine.CritterWatch` **1.0.1** in each monitored service. Confirm package dependency compatibility with pinned Wolverine. |
| CritterWatch console | `CritterWatch` and `WolverineFx.RabbitMQ`; pin versions per JasperFx Fleet.RabbitMq sample/compatibility. **⚠️ Verify** exact console dependency version compatibility. |
| Testing | Pin Alba and Wolverine test support packages compatible with Wolverine.Http; pin test host/Aspire or Testcontainers libraries if used. **⚠️ Verify** package IDs/API names for selected versions. |

Before pinning, verify against the authoritative [Wolverine LLM guide](https://wolverinefx.net/llms-full.txt), official Marten/Aspire documentation, and the [CritterStackSamples Fleet.RabbitMq sample](https://github.com/JasperFx/CritterStackSamples/tree/main/critterwatch/Fleet.RabbitMq). Commit package versions centrally (e.g., `Directory.Packages.props`) only after compatibility is confirmed.

## Delivery approach

### Walking skeleton first

Ship a thin but end-to-end path before building all capabilities: AppHost starts PostgreSQL and RabbitMQ; launch one Accounts service and the CritterWatch console; receive a synthetic `OpenAccount` request over Wolverine HTTP; append `AccountOpened` in the account tenant database; publish `AccountOpened` through durable outbox; Finance consumes it once and appends a balanced initial GL journal; CritterWatch shows the service and event stream. The first slice uses one synthetic bank, one product fixture, and no real KYC or scheduled batch. The walking skeleton proves hosting, tenant routing, durable messaging, event store, monitoring and tests together.

After it runs reliably, add the remaining Party and Product slices, then enrich Accounts and Finance, then batch processing and close/reporting. Keep each epic deployable/testable behind contracts; add second bank tenant only after the first tenant flow is automated.

### Roadmap and dependencies

```mermaid
flowchart TD
  E0[E0: Solution, Aspire, ServiceDefaults, CritterWatchConsole]
  E7[E7: Contracts, durability, error policy]
  E1[E1: Tenant resolution and database provisioning]
  WS[Walking skeleton: Accounts to Finance]
  E2[E2: Party and onboarding]
  E3[E3: Product Catalog]
  E4[E4: Deposit Accounts]
  E5[E5: Interest, fees, EOD and month-end]
  E6[E6: General Ledger, statements and as-of reporting]
  E9[E9: Testing strategy and CI]
  E8[E8: Observability and CritterWatch demo]
  E10[E10: Documentation and demo scripts]
  E0 --> E7
  E0 --> E1
  E1 --> WS
  E7 --> WS
  WS --> E2
  WS --> E3
  E2 --> E4
  E3 --> E4
  E4 --> E5
  E4 --> E6
  E5 --> E6
  E7 --> E9
  E6 --> E9
  E6 --> E8
  E8 --> E10
  E9 --> E10
```

**Dependency notes:** E0 enables the host graph and console. E7 is minimal in the walking skeleton and expanded before multiple consumers. E1 is required for every business context. E2/E3 can run in parallel after E1; E4 requires the skeleton plus Party eligibility and Product terms (initial fixtures may unblock the first slice). E5 and E6 share account transaction facts and can be developed in parallel after E4, but period close depends on both accrual completion and GL validation. E9 spans all phases; its final gate follows E6. E8 starts with skeleton health, then completes after workflows exist. E10 can draft early but final scripts/docs depend on E8.

## Epics, stories, and tasks

Owners below are suggested team roles: **Architect**, **Backend**, **Platform**, **Tester**, **Docs**. T-shirt sizes: **S** small, **M** medium, **L** large, **XL** epic-sized. Each task inherits its story's owner and size unless reassigned.

### E0 — Solution, Aspire foundation, ServiceDefaults, CritterWatchConsole

**E0-S1 — Walking-skeleton solution.** *As a developer, I want a runnable AppHost with Accounts and Finance so that I can verify the full request-to-journal path early.* **Owner:** Platform · **Size:** L

Acceptance criteria:
- Given Docker/Podman-compatible runtime and pinned SDK, when I run `dotnet run --project src/CoreBanking.AppHost`, PostgreSQL, RabbitMQ, Accounts, Finance and CritterWatchConsole start with readiness dependencies.
- Given a synthetic `OpenAccount` request, when the happy path completes, Accounts persists an event and Finance records one balanced initial journal; service databases are distinct.
- When I omit a license key, read-only monitoring and application startup still work.

Tasks:
- [ ] Create `CoreBanking.sln`, `Directory.Packages.props`, `global.json`, `src/CoreBanking.AppHost`, `src/CoreBanking.ServiceDefaults`, `src/CoreBanking.Accounts.Api`, and `src/CoreBanking.Finance.Service` with selected SDK/packages. **⚠️ Verify** current templates/package APIs.
- [ ] Add `Aspire.Hosting.PostgreSQL` and `Aspire.Hosting.RabbitMQ`; define `AddPostgres()`, `AddRabbitMQ()`, service references and `WaitFor()` in `CoreBanking.AppHost/Program.cs`.
- [ ] Add `AddDatabase()` resources for Accounts/Finance tenant DBs, each service's Wolverine master DB, and CritterWatchConsole's own DB; keep business, master and console references distinct. Aspire does not create Marten tenant mappings.
- [ ] Implement one dev-only account-opening endpoint/handler and a Finance consumer; wire `MapWolverineEndpoints()` in `CoreBanking.Accounts.Api/Program.cs`.
- [ ] Configure initial services with `IntegrateWithWolverine(x => x.MainDatabaseConnectionString = masterConnectionString)` and `AddResourceSetupOnStartup()`; verify message storage initializes in every mapped tenant database.
- [ ] Run AppHost manually and capture startup/readiness evidence before adding remaining services.

**E0-S2 — CritterWatch console host.** *As an operator, I want a local read-only CritterWatch console so that I can inspect the running service/event-store workflow.* **Owner:** Platform · **Size:** M

Acceptance criteria:
- Console is a regular ASP.NET Core project with its own Marten/Postgres DB and RabbitMQ control queue.
- Accounts and Finance register the same control queue URI and unique service queue URIs using `Wolverine.CritterWatch` 1.0.1 and event-store explorer where authorized.
- AppHost waits for console dependencies; missing `JASPERFX__LICENSEKEY` does not block free monitoring.

Tasks:
- [ ] Create `src/CoreBanking.CritterWatchConsole` with `CritterWatch` + `WolverineFx.RabbitMQ`; follow official Fleet.RabbitMq sample.
- [ ] Configure `builder.AddCritterWatch(...)` and `app.UseCritterWatch()` in console `Program.cs`; connect its own database and RabbitMQ.
- [ ] Add `Wolverine.CritterWatch` 1.0.1 to Accounts and Finance and call `AddCritterWatchMonitoring(consoleQueueUri, serviceQueueUri).EnableEventStoreExplorer = true`; set each service’s unique `ServiceName`.
- [ ] Add AppHost `AddProject` references, `WithReference()` to Rabbit/Postgres resources and `WaitFor()` dependencies; expose console endpoint. Configure dedicated console DB and the business/master DB references before startup.
- [ ] Ensure license key is an optional secret/config value only for licensed actions; never put it in source or committed settings.

### E1 — Database-per-tenant and tenant resolution

**E1-S1 — Tenant registry and database selection.** *As a bank platform operator, I want each tenant mapped to its own database in each context so that bank data has an explicit isolation boundary.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Given tenant `northbank`, when all context/bank databases are provisioned and registered, Marten resolves the mapping to `accounts-northbank`; no cross-context DB reuse.
- Given unknown/unprovisioned tenant, when a request/message arrives, it fails closed before database access and leaves no default-tenant writes.
- Unprovisioned DBs fail visibly before use. After DB creation, startup setup initializes Wolverine storage across registered tenant databases; repeatable setup is safe.

Tasks:
- [ ] Define `TenantId`, `TenantDatabaseRegistry` and connection reference/config contracts in `CoreBanking.ServiceDefaults` or a narrowly scoped infrastructure project; no shared domain model.
- [ ] Implement an allowlisted per-service tenant-to-connection registry in each `Persistence/MartenConfiguration.cs`; after DB provisioning, register each mapping with `MultiTenantedDatabases(tenancy => tenancy.AddSingleTenantDatabase(connectionString, tenantId))`.
- [ ] Configure `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = masterConnectionString)` and `AddResourceSetupOnStartup()` per service; use a master DB per context shared by that service's replicas and initialize Wolverine resources across mapped tenant DBs.
- [ ] Define bank fixtures and provision each context/bank DB plus per-service master DB using `AddDatabase()` in `CoreBanking.AppHost/Program.cs`; use `WithReference()` and `WaitFor()` for service startup. Aspire resources do not create Marten tenant mappings.
- [ ] Add idempotent database provisioning before tenant registration, then invoke Marten/Wolverine startup setup; add a `CoreBanking.TenantProvisioning` command or documented AppHost dev fixture.
- [ ] Add tests for unknown tenant, wrong database mapping and repeatable schema setup.

**E1-S2 — Trusted tenant flow over HTTP and RabbitMQ.** *As a bank API client, I want tenant identity validated at ingress and propagated through messages so that requests cannot cross bank boundaries.* **Owner:** Backend · **Size:** M

Acceptance criteria:
- Given an authenticated synthetic bank client, route tenant and credentials must match before endpoint handlers acquire a tenant Marten session.
- Given an outgoing message, its explicit contract `TenantId` and Wolverine envelope tenant come from the validated tenant; consumers validate `IMessageContext.TenantId` before opening tenant data.
- Mismatched or missing tenant values are rejected/poisoned through configured Wolverine error handling without writing to another tenant.

Tasks:
- [ ] Add development-only bank-client auth/tenant resolver in `CoreBanking.ServiceDefaults` or each API boundary; keep the trust policy explicit.
- [ ] Add shared tenant envelope middleware/policy only after verifying the supported Wolverine extension point; otherwise set `IMessageBus.TenantId` in application handlers and test its behavior.
- [ ] Add `TenantId` to all integration contracts in `CoreBanking.Contracts` and validate contract/envelope equality in consumers.
- [ ] Test HTTP tenant mismatch and Rabbit message tenant mismatch using real Wolverine envelopes/tracked sessions.

### E2 — Party & synthetic onboarding

**E2-S1 — Register and screen a synthetic party.** *As a bank onboarding clerk, I want to register a party and receive a deterministic simulated KYC decision so that account opening has an auditable eligibility fact.* **Owner:** Backend · **Size:** M

Acceptance criteria:
- Given a valid synthetic party, `POST /tenants/{tenantId}/parties` creates a Party stream and an onboarding case.
- When the fixture rule approves/rejects, the stream records decision and reason code; no real identity evidence/vendor call is used.
- Only `PartyEligible` can authorize an account opening; rejection leaves no account.

Tasks:
- [ ] Create `src/CoreBanking.Party.Api` with Wolverine.Http, Wolverine, Marten and service-specific tenant database config.
- [ ] Add `Party`, `OnboardingCase` aggregates and event types under `Domain/`; add `RegisterParty` and `RunSyntheticKyc` handlers with aggregate workflow where appropriate.
- [ ] Add `POST /tenants/{tenantId}/parties` and status GET endpoint; map via `MapWolverineEndpoints()`.
- [ ] Publish versioned `PartyEligible` / `PartyIneligible` from local transaction outbox; exclude PII/evidence details.
- [ ] Add fake KYC rules and deterministic fixtures under `CoreBanking.DemoFixtures`; mark non-production clearly.

**E2-S2 — Tenant-safe onboarding status.** *As a bank operator, I want to retrieve the party's onboarding history so that I can explain account eligibility decisions.* **Owner:** Tester · **Size:** S

Acceptance criteria:
- Given an authorized tenant and party id, status shows current projection and last update position.
- Given the same party id under another tenant, no information is exposed.

Tasks:
- [ ] Add `OnboardingStatus` projection/read model in `Party.Api/Persistence/Projections.cs`, register `ProjectionLifecycle.Async`, and configure `AddAsyncDaemon()` in Party.
- [ ] Add tenant isolation and projection freshness tests in `CoreBanking.Party.Tests`.
- [ ] Add Alba HTTP tests for status/authorization behavior after endpoint API version is pinned.

### E3 — Product Catalog and immutable versions

**E3-S1 — Publish effective-dated deposit products.** *As a product manager, I want to create and publish versioned savings terms so that each account can retain the terms in force when it opened.* **Owner:** Backend · **Size:** M

Acceptance criteria:
- A product version includes effective date, currency, rate, fee rules, day-count convention and rounding policy.
- Published version is immutable; changes create a new version with explicit effective date.
- Account opening references an eligible version and stores a terms snapshot.

Tasks:
- [ ] Create `src/CoreBanking.Products.Service` and tenant-scoped Marten configuration.
- [ ] Implement `DepositProduct` aggregate events (`ProductDrafted`, `ProductTermsDefined`, `ProductVersionPublished`, `ProductRetired`) and version document.
- [ ] Add product command handlers and validation for effective-date ordering and supported currency/rate values.
- [ ] Publish `ProductVersionPublished` DTO from `CoreBanking.Contracts` after local commit.
- [ ] Add tests proving published version immutability and new-account-only effect of later versions.

**E3-S2 — Product read API and catalog projection.** *As bank staff, I want to query available product versions so that I can select the correct terms when opening an account.* **Owner:** Backend · **Size:** S

Acceptance criteria:
- Query returns only published/effective products for the requested tenant/date.
- Retired and future-dated products are not offered as currently available.

Tasks:
- [ ] Add query/read model and HTTP GET endpoint in `Products.Service/Endpoints/` using `MapWolverineEndpoints()`.
- [ ] Add temporal/effective-date boundary tests, including timezone/business-date behavior.

### E4 — Deposit Accounts lifecycle and sub-ledger

**E4-S1 — Open eligible deposit account.** *As a bank clerk, I want to open an account for an eligible party on an immutable product version so that the account has an auditable start state.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Account opening requires same-tenant `PartyEligible` and published product version.
- `AccountOpened` includes immutable product terms snapshot and opening date; duplicate idempotency key returns the existing account.
- Finance receives one account-opened fact and books one balanced opening journal as configured.

Tasks:
- [ ] Implement `DepositAccount` aggregate and lifecycle events in `CoreBanking.Accounts.Api/Domain/`.
- [ ] Add `OpenDepositAccount` handler with verified aggregate-handler workflow and tenant-scoped Marten session.
- [ ] Consume `PartyEligible` and product version fact; validate tenant, effective date and version in `Accounts.Api/Handlers/`.
- [ ] Add HTTP open/status endpoints and `MapWolverineEndpoints()`.
- [ ] Publish `AccountOpened` via durable outbox; Finance consumer writes initial journal.

**E4-S2 — Post deposit/withdrawal and hold operations.** *As an account servicing operator, I want to post permitted account transactions and holds so that sub-ledger state reflects the account's lifecycle and available funds.* **Owner:** Backend · **Size:** XL

Acceptance criteria:
- Deposits, withdrawals, holds and releases append immutable events; idempotency prevents double posting.
- Frozen/dormant/closed state blocks prohibited debits; holds cannot exceed available balance.
- All monetary values use a documented minor-unit/decimal strategy and a single account currency.

Tasks:
- [ ] Implement `PostDeposit`, `PostWithdrawal`, `PlaceFundsHold`, `ReleaseFundsHold` command handlers and event-sourced decisions.
- [ ] Add uniqueness constraint/idempotency store keyed by tenant + caller key + operation purpose.
- [ ] Publish `AccountTransactionPosted` with stable source event id, currency, business date and operation key.
- [ ] Register account transaction/balance read models with `ProjectionLifecycle.Async`, configure `AddAsyncDaemon()` in Accounts, and expose current/available balance with projection position.
- [ ] Add lifecycle tests for frozen, dormant, closed and held funds.

**E4-S3 — Temporal balance and lifecycle controls.** *As an auditor, I want to query account state as of a business date and see freeze/dormancy/closure events so that historical decisions are explainable.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- `GET .../balance?asOfTimestamp=` returns timestamp-based replay and its persisted event timestamp boundary/watermark; separate `businessDate` queries require a documented effective-time policy.
- A freeze does not erase or rewrite prior postings; as-of balances before/after events are reproducible.
- Timestamp replay is not described as business-effective-date replay. Invalid timestamps are rejected; timezone, late-arrival and correction rules for business dates are explicit and tested.

Tasks:
- [ ] Implement recorded-time replay in `Accounts.Api/Queries/BalanceAsOfQuery.cs` with Marten `FetchStreamAsync(streamId, timestamp: ...)` or `AggregateStreamAsync<T>(streamId, timestamp: ...)`; pin/test the chosen overload.
- [ ] Keep event metadata `Timestamp` (normally append/record time; may be overridden) distinct from domain `OccurredAt` / business-effective date. Define separate query semantics and replay policy for late/corrected facts.
- [ ] Add indexed/snapshot optimization only after baseline replay correctness tests pass.
- [ ] Add freeze/unfreeze/dormancy/close command handlers and HTTP routes.
- [ ] Add cutoff tests distinguishing persisted event `Timestamp` from `OccurredAt` / business date, including late arrivals, corrections, timezone/day boundaries and deterministic ordering.

### E5 — Interest & Fees, EOD and month-end

**E5-S1 — Calculate deterministic daily accrual batch.** *As an operations user, I want to calculate daily interest and fees for a bank business date so that balances reflect published product terms without duplicate accruals.* **Owner:** Backend · **Size:** XL

Acceptance criteria:
- Batch is keyed by tenant, explicitly defined bank business date, run type and calculation/product version; replay is idempotent. Define timezone, cutoff, holiday calendar, day-count and late-posting treatment.
- Calculation records rate version, basis balance, day-count, rounding and amount for audit.
- Each result posts through Accounts and results in corresponding Finance facts; no multi-service transaction is claimed.

Tasks:
- [ ] Create `src/CoreBanking.Accruals.Service` and `AccrualBatch`/calculation aggregate events.
- [ ] Define explicit demo day-count and rounding policy; use synthetic accounts and deterministic clock.
- [ ] Implement `RunDailyAccrual` batching by tenant/account and persist checkpoint/results before publishing account accrual commands.
- [ ] Add unique accrual operation keys and resume logic for partial batch failure.
- [ ] Record business-effective date and persisted event timestamp/position for each accrual input/result; define effects of late corrections on closed/reopened periods.
- [ ] Add golden tests for boundaries, leap day, rounding, product version change and duplicate run id.

**E5-S2 — Schedule runs and capitalize period interest.** *As a bank operations scheduler, I want to trigger EOD and month-end jobs at business-calendar cutoffs so that daily accrual and capitalization happen in the correct period.* **Owner:** Platform · **Size:** L

Acceptance criteria:
- Daily and month-end messages survive process restart using configured durable scheduling/storage.
- Repeated schedule delivery is idempotent; stale/duplicate hold-expiry messages cannot alter confirmed holds.
- Business date and timezone are explicit in messages and audit facts.

Tasks:
- [ ] Verify `IMessageBus.ScheduleAsync(message, dueTime)` and durable scheduler configuration/cancellation semantics against pinned Wolverine docs/packages. **⚠️ Verify before coding.**
- [ ] Implement `ScheduleDailyAccrual` and `CapitalizeInterest` message flow with stable run keys.
- [ ] Implement month-end `InterestCapitalized` events and period close dependency.
- [ ] Add restart, duplicate schedule, DST/business-calendar and stale expiry tests.
- [ ] Document a fast deterministic demo clock/calendar; never rely on waiting real days.

### E6 — General Ledger, Statements, trial balance and as-of reporting

**E6-S1 — Post balanced GL transactions from sub-ledger facts.** *As a controller, I want each source account event mapped to a balanced general-ledger journal so that bank totals reconcile to the sub-ledger.* **Owner:** Backend · **Size:** XL

Acceptance criteria:
- Each journal balances debit/credit per tenant and currency; source-event id uniqueness prevents repeat posting.
- One source fact produces no more than one GL transaction; failed/unbalanced postings are not committed.
- Trial balance is derived from Finance-owned events/projections only.

Tasks:
- [ ] Create `src/CoreBanking.Finance.Service/Domain/GLJournalTransaction.cs` and mapping from `AccountTransactionPosted` / accrual events.
- [ ] Implement source-event idempotency and double-entry validation before appending GL events.
- [ ] Add Wolverine handler to consume integration facts via durable inbox and Marten transaction.
- [ ] Register trial-balance projection with `ProjectionLifecycle.Async` and configure `AddAsyncDaemon()` in Finance; test freshness, daemon recovery/rebuild and each mapped tenant DB.
- [ ] Test replay/duplicate delivery, imbalance rejection and projection rebuild.

**E6-S2 — Close periods and produce statements.** *As a bank controller, I want period-close and statement artifacts so that end-of-period reports are reproducible from account facts.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Period cannot close until required accrual, capitalization and GL validation results are present.
- Statement output is tenant/account/date scoped, records a projection/event watermark and is immutable once issued (correction creates a replacement).
- Query exposes projection freshness; no reads from Accounts' database.

Tasks:
- [ ] Implement `AccountingPeriod` process/aggregate and `CloseAccountingPeriod` gates for EOD batch completion and trial balance.
- [ ] Register Finance-owned statement projection with `ProjectionLifecycle.Async`, run it through `AddAsyncDaemon()`, and publish `StatementAvailable` at the defined completion boundary.
- [ ] Add statement/status HTTP read endpoints in Finance service if required; otherwise expose the local API through a demo client.
- [ ] Add as-of statement tests comparing lines with sub-ledger events/watermark; assert projection lag is visible and every tenant DB is processed by the daemon.
- [ ] Add correction/re-issue flow that appends a replacement statement event, never mutates issued history.

### E7 — Cross-cutting contracts, durability, error policy, idempotency

**E7-S1 — Versioned inter-context contracts.** *As a service owner, I want stable versioned DTOs so that contexts can evolve without sharing their internal models.* **Owner:** Architect · **Size:** M

Acceptance criteria:
- Contract project contains only integration messages, identifiers and serialization policy.
- Commands are directed requests; past-tense events describe committed facts.
- Contract compatibility tests validate additive evolution and tenant/correlation metadata.

Tasks:
- [ ] Create `src/CoreBanking.Contracts` and define messages from proposal 05: party/product/account/accrual/period/statement events and commands.
- [ ] Add contract version policy, required tenant/account/product/business-date fields and serialization tests.
- [ ] Add `CoreBanking.Contracts.Tests` for JSON compatibility; prohibit references to Marten domain classes.
- [ ] Document queue ownership, producer/consumer matrix and topology in `docs/architecture/messaging.md`.

**E7-S2 — Durable transactions, error queues, retries and idempotency.** *As an operator, I want messages to survive outages and failed work to be inspectable/replayable so that bank facts are neither silently lost nor duplicated.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Services run in `DurabilityMode.Balanced`, `AutoApplyTransactions()`, `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = ...)`, and `AddResourceSetupOnStartup()`; local state and messages commit together and storage is initialized across tenant DBs.
- Transient failures follow a bounded Wolverine retry policy; exhausted messages enter Wolverine error queues and can be replayed after repair.
- This sample deliberately disables native Rabbit DLX and uses Wolverine error queues, following Fleet.RabbitMq; verify against pinned transport/endpoint durability. Dedupe guards protect replay. This is a project policy, not a universal DLX limitation.

Tasks:
- [ ] Add common host setup to each service `Program.cs`: `Durability.Mode = DurabilityMode.Balanced`, `AutoApplyTransactions()`, `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = ...)`, and `AddResourceSetupOnStartup()`.
- [ ] Configure producer/consumer topology and durable inbox/outbox; **⚠️ Verify** queue ownership, retry/error policy, and native-DLX disablement for selected durable endpoints.
- [ ] Follow Fleet.RabbitMq's deliberate policy: disable native Rabbit DLX and configure Wolverine retry/error queues; validate every endpoint durability mode. This is this application's choice, not a claim that native DLX is universally unsupported.
- [ ] Implement idempotency keys for HTTP commands and stable source-event keys for downstream consumers.
- [ ] Add Wolverine tracked-session integration test for outbox publish, duplicate delivery, transient retry and error-queue replay.

### E8 — Observability and CritterWatch walkthrough

**E8-S1 — Monitor service and event-store operations.** *As an operator, I want to inspect each service queue, event store and projection progress so that I can diagnose a stalled EOD run.* **Owner:** Platform · **Size:** M

Acceptance criteria:
- Console is a separate project and separate Postgres database, connected to shared Rabbit control queue; each service has its unique queue URI and `ServiceName`.
- Event store explorer is enabled only for intended services and test data is synthetic.
- Read-only monitoring works without a commercial key; key is not committed and only licenses operator actions.

Tasks:
- [ ] Verify exact package references against Fleet.RabbitMq sample: `Wolverine.CritterWatch` 1.0.1 for services; `CritterWatch` + `WolverineFx.RabbitMQ` for console.
- [ ] Configure `AddCritterWatchMonitoring(consoleQueueUri, serviceQueueUri).EnableEventStoreExplorer = true` per service, following Fleet.RabbitMq; verify package compatibility at the pinned version.
- [ ] Configure console `builder.AddCritterWatch(...)` and `app.UseCritterWatch()` with its dedicated Marten DB/control queue.
- [ ] Add `AddPostgres()`, `AddDatabase()`, `AddRabbitMQ()`, `WithReference()` and `WaitFor()` to `CoreBanking.AppHost`; explicitly map tenant registry/master connections because Aspire does not configure Marten mappings.
- [ ] Validate optional `JASPERFX__LICENSEKEY` propagation without storing it in source, docs examples, or checked-in Aspire config.

**E8-S2 — Demonstrate operations/failure recovery.** *As a demo presenter, I want a repeatable outage and replay scenario so that the monitoring story is observable.* **Owner:** Docs · **Size:** S

Acceptance criteria:
- Demo clearly distinguishes service health, Rabbit listener health, backlog/error queues and event-store/projection state.
- Recovery after restart/replay is visible and does not duplicate account/GL effects.

Tasks:
- [ ] Add Development-only fault switches to Accruals/Finance with explicit safe defaults.
- [ ] Add demo assertions for EOD progress, failure, retry/replay and projection completion.
- [ ] Capture stable service/queue identifiers and expected CritterWatch screens in demo notes.

### E9 — Testing strategy and CI

**E9-S1 — Domain and HTTP tests.** *As a maintainer, I want fast tests for domain invariants and endpoints so that regressions are caught before infrastructure tests.* **Owner:** Tester · **Size:** L

Acceptance criteria:
- Account/product/party/accrual/GL decisions have unit tests for core rules.
- HTTP behavior is covered through Alba with tenant authorization and expected responses.
- No test requires real KYC, bank, payment or CritterWatch commercial service.

Tasks:
- [ ] Create test projects for Party, Products, Accounts, Accruals, Finance and shared contract tests.
- [ ] Add Alba tests for Wolverine.Http registration, status/error responses, authorization and tenant path handling; **⚠️ Verify** Alba package/test-host setup for pinned Wolverine.Http version.
- [ ] Cover product immutability, party gating, lifecycle, rounding, journal balance, timestamp replay vs business-effective time, and async projection lag/rebuild for tenant DBs.
- [ ] Use deterministic clock, tenant fixtures and synthetic data builders; prohibit production credentials/secrets.

**E9-S2 — Messaging and full Aspire integration tests.** *As a maintainer, I want to verify reliable cross-context flows with real persistence and broker behavior so that contracts and durability work together.* **Owner:** Tester · **Size:** XL

Acceptance criteria:
- Tracked-session tests verify message flow/outbox/inbox, retries, duplicate delivery and error-queue replay.
- Aspire integration test or Testcontainers test starts Postgres/Rabbit and validates the full walking skeleton.
- Cross-tenant tests prove same account identifiers map to isolated databases.

Tasks:
- [ ] Add Wolverine tracked-session tests for `AccountOpened` to Finance and duplicate source-event handling.
- [ ] Add Aspire testing package or Testcontainers setup after confirming supported APIs; **⚠️ Verify** package id and resource wait model.
- [ ] Add full-stack tests for one bank, then two tenants; assert no cross-database visibility.
- [ ] Add test of read-only startup without `JASPERFX__LICENSEKEY`; avoid licensed operator-action assertions in CI.
- [ ] Add CI commands for build, unit/contract tests, integration tests and AppHost smoke test with bounded runtime.

### E10 — Documentation and scripted demo

**E10-S1 — Clone/run guide and architecture documentation.** *As a new developer, I want clear prerequisites and one command to launch the synthetic bank so that I can explore the stack without manual infrastructure setup.* **Owner:** Docs · **Size:** M

Acceptance criteria:
- README documents SDK/container prerequisites, AppHost command, service map, synthetic-data boundary and optional license-key behavior.
- Architecture docs explain ownership, tenant DB mapping, event flow and message contracts.
- Setup never requires a real vendor credential.

Tasks:
- [ ] Add repo `README.md` quick start with `dotnet run --project src/CoreBanking.AppHost` and expected URLs/resources.
- [ ] Add `docs/architecture/core-banking-context-map.md` and `docs/architecture/messaging.md` matching implemented queues/contracts.
- [ ] Document `global.json`/package pins, tenant provisioning, migrations and reset/cleanup workflow.
- [ ] Add explicit synthetic-only/no-regulatory-compliance disclaimer and optional `JASPERFX__LICENSEKEY` guidance.

**E10-S2 — Deterministic walkthrough scripts.** *As a presenter, I want scripts for onboarding, EOD close and temporal queries so that demos are reproducible.* **Owner:** Docs · **Size:** M

Acceptance criteria:
- Scripts create synthetic bank/party/product/account state, run EOD/month-end, query as-of balance, and demonstrate failure/recovery.
- Expected API responses, events, queue activity and projection watermarks are listed.
- Reset/re-run produces the same logical outcomes without duplicate postings.

Tasks:
- [ ] Add `scripts/demo/01-open-account` requests (curl/http file or checked-in safe data) and expected result notes.
- [ ] Add `scripts/demo/02-end-of-day` and `03-as-of-and-recovery` with deterministic clock/batch keys.
- [ ] Add `scripts/demo/reset` guidance for synthetic databases; avoid destructive commands outside named dev resources.
- [ ] Validate every walkthrough from a clean AppHost start and capture CritterWatch navigation steps.

## Definition of Done

- [ ] Version pins are compatible and recorded; all remaining `⚠️ Verify` items have decisions/evidence before implementation uses the API.
- [ ] `dotnet run --project src/CoreBanking.AppHost` starts dependencies, five context services and CritterWatchConsole with explicit readiness dependencies.
- [ ] Walking skeleton and all vertical slices run with synthetic tenants/data; service boundaries have distinct tenant-aware databases and no cross-context DB access.
- [ ] HTTP tenant authorization and Rabbit envelope/contract tenant consistency are validated; unknown/mismatched tenants fail closed.
- [ ] Core streams are append-only, product terms are versioned/snapshotted, as-of balances are reproducible, EOD reruns are idempotent, and every GL journal balances by tenant/currency.
- [ ] Durable inbox/outbox and `AutoApplyTransactions()` are active in services; retry/error queue/replay are demonstrated without Rabbit-native DLX configuration.
- [ ] CritterWatch uses verified sample wiring and separate store; read-only works without license key; secret is never committed.
- [ ] Unit, contract, Alba, tracked-session, tenant DB setup, async daemon/projection lag+rebuild, and full Aspire/Testcontainers tests pass; demos pass from clean state.
- [ ] Documentation clearly labels KYC, data, balances and rails as simulated; no unsupported compliance/security claims.

## Risk register

| Risk | Impact | Mitigation / owner |
|---|---|---|
| Tenant routing or message metadata crosses bank boundary | Critical data-isolation failure | Resolve tenant from authenticated identity, check contract/envelope equality, fail closed; automated HTTP and Rabbit isolation tests. **Backend / Tester** |
| Duplicate EOD run credits interest or duplicates GL | Incorrect account/financial state | Stable run/source-event keys, unique constraints, durable inbox, replay tests and explicit calculation version. **Backend / Tester** |
| Concurrent account debits overdraw funds | Broken ledger invariant | Decide serialization/version strategy before account posting; test parallel withdrawals and bounded optimistic conflict retry. **Architect / Backend** |
| Product rate/effective date or business-date semantics ambiguous | Unreproducible accrual/as-of state | Define effective-time vs recorded timestamp, bank timezone/cutoff/holidays, immutable terms, rounding and late-correction rules; golden tests. **Architect / Backend** |
| Scheduler durability/cancel semantics differ by version | Missed/duplicate close or stale hold expiry | Verify `ScheduleAsync` persistence and cancellation; use stable batch identity and generation-check timers; restart tests. **Platform / Tester** |
| Rabbit topology/error policy misconfigured | Work dropped, stuck, or routed incorrectly | Verify publisher/listener queues and Wolverine error-queue policy for each durable endpoint mode; follow the sample policy disabling native DLX; test broker outage and replay. **Platform / Backend** |
| Tenant or Wolverine master DB missing at startup | Store mapping/message storage unavailable | Provision tenant and per-service master DBs first; use explicit registry, `MainDatabaseConnectionString`, `AddResourceSetupOnStartup()` and `WaitFor()`; test startup failure/recovery. **Platform** |
| CritterWatch license/package/config prevents local run | Observability demo blocked | Pin 1.0.1 sample pattern; license key optional for read-only; AppHost health endpoints/logs remain available without paid actions. **Platform / Docs** |
| Financial vocabulary implies production/regulatory readiness | Unsafe user expectations | Synthetic-only fixture and explicit disclaimer in UI, docs and scripts; no real vendors/funds. **Docs / Architect** |
| As-of replay or async projections slow/stale across tenant DBs | Poor latency/incomplete reporting | Use timestamp replay and label business-effective time separately; register `ProjectionLifecycle.Async`, run `AddAsyncDaemon()` per mapped DB, expose lag/watermarks, test recovery/rebuild. **Backend** |

## Open questions / verification gates

1. **Business-date semantics:** Define bank timezone, EOD cutoff, holiday calendar, interest day-count, and domain `OccurredAt`/effective date versus Marten event metadata `Timestamp` (normally append/record time, though it may be overridden). Marten timestamp replay through `FetchStreamAsync(streamId, timestamp: ...)` or `AggregateStreamAsync<T>(streamId, timestamp: ...)` does not itself implement a business-effective-date query. Specify late arrivals, corrections, period reopen policy and ordering, then test cutoff boundaries.
2. **Scheduler durability/cancellation:** Is scheduled work durable under the selected Wolverine configuration and `DurabilityMode.Balanced`, and what are cancellation/replace semantics for EOD, month-end and hold expiry? Verify against pinned docs and restart tests; `ScheduleAsync` alone does not define persistence or business-calendar semantics.
3. **Account concurrency:** Which supported strategy enforces available-funds decisions across concurrent commands—Marten stream optimistic concurrency, account-key partitioning, or another explicit mechanism? Verify with current docs and load/concurrency tests, including competing withdrawals and hold-vs-withdrawal races, before claiming serialization.
4. **Rabbit topology/dead-letter policy:** Pin exact queue ownership, listener/publisher setup and retry/error-queue APIs for durable endpoint modes. This project follows Fleet.RabbitMq by disabling Rabbit-native DLX and using Wolverine error queues, but verify this chosen policy and replay behavior with integration tests; native DLX is not universally unsupported.
5. **Async projection operations:** Confirm test/runtime configuration for `ProjectionLifecycle.Async` and `AddAsyncDaemon()` across every tenant database; assert lag visibility, recovery/rebuild and readiness behavior rather than assuming synchronous updates.
6. **CritterWatch console versions:** Confirm `CritterWatch` / `WolverineFx.RabbitMQ` pins compatible with service `Wolverine.CritterWatch` 1.0.1 and selected Wolverine version using official sample/package metadata.
7. **Testing stack:** Choose Alba and tracked-session package versions plus Aspire testing or Testcontainers based on compatibility and CI runtime; document exact packages after restore validation.

## Demo-readiness checklist

- [ ] Fresh clone has documented .NET SDK and container-runtime prerequisites; no secret file or external vendor account is required.
- [ ] Single AppHost command starts PostgreSQL, RabbitMQ, five business services and CritterWatchConsole; readiness is green before demo requests.
- [ ] `northbank` synthetic tenant is provisioned with one published savings product and an eligible synthetic party; no real identity data is seeded.
- [ ] Open/fund account shows immutable product version and balanced initial GL journal; repeated idempotency key produces no duplicate.
- [ ] Freeze/unfreeze and timestamp-based `asOfTimestamp` replay show historical state/balance with persisted-event boundary; business-effective `asOf` is clearly separate and projection watermark/lag is visible.
- [ ] Daily accrual and month-end capitalization run under a deterministic demo clock and are safe to repeat.
- [ ] Async daemon projections are caught up or visibly lagging; trial balance balances per currency and statements show period/watermark.
- [ ] Finance outage or injected accrual failure is visible in CritterWatch/Wolverine error queue, then recovers without duplicate posting.
- [ ] Same account number under a second tenant is isolated in a different tenant database.
- [ ] Demo explains that this is a synthetic teaching system, not a bank, KYC service, ledger for real funds, or compliance implementation.
- [ ] Read-only CritterWatch works without `JASPERFX__LICENSEKEY`; if a licensed key is used locally, it is injected securely and never shown or committed.
