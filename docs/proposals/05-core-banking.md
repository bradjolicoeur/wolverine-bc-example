# Proposal 05 — Multi-tenant core banking system of record

## Summary / elevator pitch

Build a simulated core banking platform for multiple banks or credit unions. It owns customer/party onboarding, versioned deposit products, the long-lived lifecycle and sub-ledger of deposit accounts, interest/fee accrual, and general-ledger/statements projections. Each bank is a tenant; each bounded context stores its own facts and publishes versioned outcomes over RabbitMQ. The system processes a bank's end-of-day accrual and close, then answers an as-of balance or statement query from its event history and projections.

**One-line demo:** onboard a fictional customer, open a savings account on product version 3, post deposits, freeze then reactivate it, run end-of-day interest accrual and month-end capitalization, and inspect the account history, balanced GL and generated statement.

**Safety boundary:** all institutions, customers, accounts, screening outcomes, rates and postings are fictional. KYC, sanctions screening, cash movement, credit bureau access and payment rails are deterministic local simulations. Do not connect to real funds, customers, or vendors.

## Why this teaches the Critter Stack

- Unlike proposal 04's transfer-and-settlement workflow, this is the bank's long-lived **system of record**: party identity, product terms, account lifecycle, sub-ledger and period-close artifacts.
- Deposit-account and product-version histories make event sourcing useful for audit, replay and point-in-time queries; product terms are snapshotted when an account opens.
- Interest/fee calculation illustrates scheduled, partitioned tenant work and idempotent batch processing; end-of-day close is a process, not a single giant transaction.
- A balanced general ledger demonstrates double-entry invariants, while statements and trial balance are asynchronous projections that can be rebuilt.
- Bank-as-tenant lets the proposal demonstrate a stricter database-per-tenant isolation model and contrast it with the conjoined tenancy in the earlier options.

## Bounded contexts (5)

Each context is an independently deployable service with its own Marten configuration and database ownership. The local deployment uses one Aspire-managed PostgreSQL server; each service owns separate databases per bank tenant. No service reads another's database. If provisioning ten local databases for two banks is too heavy in the first vertical slice, begin with one synthetic bank tenant while keeping the per-tenant connection registry and provisioning path explicit.

| Context / service | Responsibilities and owned data | Marten/Postgres boundary |
|---|---|---|
| **Party & Onboarding** (`Party.Api`) | Own synthetic customer/organization identity, consent, onboarding case and simulated KYC decision; publish whether a party may hold an account. | One `party-{tenant}` DB per bank; `Party` and `OnboardingCase` streams plus onboarding status projection. |
| **Product Catalog** (`Products.Service`) | Own deposit product definitions, effective-dated rate/fee versions, product publication/retirement and immutable term snapshots. | One `products-{tenant}` DB per bank; `DepositProduct` streams and versioned product documents. |
| **Deposit Accounts** (`Accounts.Api`) | Own account lifecycle, holds, deposit/withdrawal/fee/interest sub-ledger entries and account balance source events. | One `accounts-{tenant}` DB per bank; `DepositAccount` streams, `FundsHold` streams and account transaction projection. |
| **Interest & Fees** (`Accruals.Service`) | Own daily accrual batches, calculation inputs/results, capitalization runs and idempotent retry/reconciliation state. | One `accruals-{tenant}` DB per bank; `AccrualBatch`/`CapitalizationRun` streams and calculation snapshots. |
| **General Ledger & Statements** (`Finance.Service`) | Own double-entry GL journals, period close/trial-balance projections and generated customer statement artifacts from published account facts. | One `finance-{tenant}` DB per bank; `GLJournalTransaction`, `AccountingPeriod` streams and async trial-balance/statement projections. |

**Ownership rule:** Party authorizes the relationship, Products defines terms, Accounts records the customer's account facts and sub-ledger, Accruals decides computed interest/fees, and Finance owns the institutional GL and reporting artifacts. Finance never changes account state; Accounts never edits GL journals.

## Context map and integration style

```mermaid
flowchart LR
  Client[Bank staff / demo client] -->|HTTP| P[Party & Onboarding]
  P -->|PartyEligible| A[Deposit Accounts]
  C[Product Catalog] -->|ProductVersionPublished| A
  Client -->|HTTP: open / service account| A
  A -->|AccountOpened / AccountTransactionPosted| F[General Ledger & Statements]
  A -->|AccrualRequested / AccrualBasisChanged| I[Interest & Fees]
  I -->|InterestAccrued / FeeAssessed| A
  I -->|DailyAccrualCompleted / PeriodCapitalizationCompleted| F
  F -->|StatementAvailable / PeriodClosed| Client
```

- **Directed commands** (`StartOnboarding`, `OpenDepositAccount`, `PostAccountTransaction`, `RunDailyAccrual`, `CapitalizeInterest`, `CloseAccountingPeriod`) ask one owner to act. They are not facts and must be idempotent.
- **Published integration events** (`PartyEligible`, `ProductVersionPublished`, `AccountOpened`, `AccountFrozen`, `AccountTransactionPosted`, `InterestAccrued`, `FeeAssessed`, `DailyAccrualCompleted`, `PeriodCapitalizationCompleted`, `AccountingPeriodClosed`, `StatementAvailable`) announce committed outcomes to independently owned subscribers.
- Integration DTOs live in `CoreBanking.Contracts`; they carry `TenantId`, account/party/product identity, immutable product version where applicable, correlation and contract version. Never publish internal Marten event CLR types or KYC evidence/secret details.
- Use service-owned RabbitMQ queues/bindings. Each producer commits its local Marten event/document work and durable outgoing message through Wolverine's outbox; consumers use the durable inbox and local transaction to avoid duplicate effects. Cross-context work is eventual, not a shared transaction.
- End-of-day batches partition by tenant, business date and currency. A failed batch can retry or resume individual accounts; the batch id and calculation version make reruns deterministic and deduplicated.

## Capability coverage

| Capability | Concrete demonstration |
|---|---|
| HTTP / Wolverine.Http | Party exposes `POST /tenants/{tenantId}/parties` and onboarding status; Accounts exposes `POST /tenants/{tenantId}/accounts`, `GET .../{accountId}/balance?asOf=...`, and freeze/unfreeze endpoints. Map Wolverine endpoints with `MapWolverineEndpoints()`. |
| Messaging | Party publishes `PartyEligible`; Product Catalog publishes a product version; Accounts consumes both; account transactions feed Finance; Accruals publishes interest/fee decisions back to Accounts. |
| Multi-tenancy | Bank/credit union is tenant. Primary deployment uses Marten database-per-tenant for each context to isolate bank records, schema setup and resource budgets; see tenancy section. |
| Event sourcing | `Party`, `DepositProduct`, `DepositAccount`, `AccrualBatch` and `GLJournalTransaction` have event streams; historical balances and account lifecycle are replayable as of an event/time boundary. |
| CritterWatch | Monitored services reference `Wolverine.CritterWatch` 1.0.1 and register `AddCritterWatchMonitoring(consoleQueueUri, serviceQueueUri).EnableEventStoreExplorer = true`. A dedicated console uses `CritterWatch` + `WolverineFx.RabbitMQ`, `builder.AddCritterWatch(...)`, and `app.UseCritterWatch()`. Read-only monitoring is free; licensed operator actions/MCP require `JASPERFX__LICENSEKEY`. |
| Aspire | AppHost provisions PostgreSQL, RabbitMQ, per-context/per-tenant database resources, service projects and a separate CritterWatchConsole with its own Postgres database. Wire resource references and `WaitFor` dependencies; run with one AppHost command and local container runtime. |
| Sagas / process managers (optional) | Party onboarding case coordinates synthetic KYC decisions; `AccountingPeriodClose` coordinates accrual completion, capitalization and GL reconciliation. Store workflow state only in the owning context. |
| Scheduled messages (optional) | Schedule `RunDailyAccrual` by bank business calendar/time zone, plus hold expiry; schedule period capitalization after daily batches close. Use stable `(tenant, date, run type, product version)` keys so a re-fired schedule is idempotent. Wolverine's LLM guide documents `IMessageBus.ScheduleAsync(message, dueTime)`; pin the scheduler/durability setup. |
| Durable outbox/inbox | Configure `Durability.Mode = DurabilityMode.Balanced` and `Policies.AutoApplyTransactions()` in each service, with Marten `.IntegrateWithWolverine()`. The durable outbox/inbox commits local state and messages together and safely deduplicates redelivery. |
| Projections / async daemon | Accounts' available/current balance; Finance's account statement lines, GL trial balance and period report; Party's onboarding status. Register projections with `ProjectionLifecycle.Async` and run Marten's `AddAsyncDaemon(...)` in each owning service; show eventual freshness/rebuild. |
| Error handling / retries / dead letters | Inject a calculation failure or stop Finance during EOD. Use Wolverine retries and Wolverine's durable error queues for exhausted messages; repair inputs and replay through the Wolverine path. Do not configure Rabbit-native dead-letter exchanges for this pattern. |
| Idempotency | `Idempotency-Key` for account opening/transactions; unique accrual operation key per tenant/account/business date/product version; GL journal uniqueness per source event prevents a repeated integration event posting twice. |

## Tenancy model and propagation

Choose **Marten database-per-tenant** as the primary production-like model here. A bank is a legal/regulatory boundary with independent data custody, retention, restore and operational scaling requirements; a tenant column/conjoined event store is less illustrative for a core banking system of record. Each service has its own database for each bank (e.g., `accounts-northbank`, `accounts-harborcu`), while a single local PostgreSQL server keeps the Aspire demo lightweight. Document the operational cost: database count, tenant provisioning, connection management and schema migrations grow with tenants. Product catalog could be platform-shared in a real provider, but this proposal keeps bank-authored product terms isolated.

Marten's static database-per-tenant configuration is `m.MultiTenantedDatabases(tenancy => tenancy.AddSingleTenantDatabase(connectionString, tenantId))`; all tenant databases must already exist because this configuration does not create databases. Wolverine's Marten integration also requires a `MainDatabaseConnectionString` for coordination; register `AddResourceSetupOnStartup()` so Wolverine message storage is initialized in the tenant databases. See the [Marten multi-tenancy guide](https://martendb.io/configuration/multitenancy.html) and [Wolverine's Marten multi-tenancy guide](https://wolverinefx.net/guide/durability/marten/multi-tenancy).

1. Resolve `tenantId` from authenticated bank credentials and route authorization. Never accept a caller-selected tenant without checking the client entitlement.
2. Use that verified id to select the tenant's database in each service and set outgoing `Envelope.TenantId` / `IMessageBus.TenantId`. The Wolverine guide documents tenant propagation and consumer `IMessageContext.TenantId`; validate the envelope tenant against the contract and service authorization before opening the tenant's Marten session.
3. Carry explicit `TenantId` in integration contracts for auditability and non-Wolverine consumers. Account numbers and product ids are only unique within the bank tenant.
4. CritterWatch shared control queue is infrastructure-wide; every monitored service has its own service queue URI and its own tenant-aware Marten store. Do not let monitoring configuration collapse or bypass tenant data ownership.

## Key event streams, aggregates, and sample events

| Aggregate / stream | Representative events |
|---|---|
| `Party` (`PartyId`) | `PartyRegistered`, `ConsentRecorded`, `IdentityEvidenceSubmitted` (synthetic reference only), `KycCheckRequested`, `KycApproved`, `KycRejected`, `PartyRestricted`, `PartyClosed` |
| `DepositProduct` (`ProductId`) | `ProductDrafted`, `ProductTermsDefined`, `ProductRateChanged`, `ProductFeeChanged`, `ProductVersionPublished`, `ProductRetired` |
| `DepositAccount` (`AccountId`) | `AccountOpened`, `InitialFundingPosted`, `FundsHeld`, `FundsReleased`, `DepositPosted`, `WithdrawalPosted`, `AccountFrozen`, `AccountUnfrozen`, `AccountBecameDormant`, `InterestCredited`, `FeeDebited`, `AccountClosed` |
| `AccrualBatch` (`BatchId`) | `DailyAccrualStarted`, `AccountAccrualCalculated`, `AccrualSkipped`, `DailyAccrualCompleted`, `PeriodCapitalizationStarted`, `InterestCapitalized`, `PeriodCapitalizationCompleted`, `AccrualBatchFailed` |
| `GLJournalTransaction` / `AccountingPeriod` | `GLPostingCreated`, `GLPostingBalanced`, `SourceEventLinked`, `AccountingPeriodOpened`, `TrialBalanceValidated`, `AccountingPeriodClosed`, `StatementGenerated`, `StatementDelivered` |

**Product versioning:** publishing a product creates an immutable, effective-dated version. `AccountOpened` stores the selected version and a snapshot of applicable rate/fee terms. Later catalog changes affect new accounts or explicit account migrations only; the account history retains which terms were in force.

**As-of balance and audit:** Account service can compute balance as of a business timestamp by replaying that account's stream through the chosen event/timestamp boundary, or serve an indexed projection that records a known position plus replay tail. Expose both `asOf` and the effective business date; corrections are new events, never edits. A statement query should identify its projection/event watermark and avoid implying that an asynchronously generated statement includes later facts.

**Accounting invariants:** each GL journal must balance debits and credits per tenant, currency and source posting; each account's transaction ordering follows Marten stream concurrency. Interest/fee amounts use decimal or integer minor-unit arithmetic with documented day-count convention and rounding; product version and calculation inputs are retained for reproducibility.

## Demo scenarios / walkthroughs

1. **Onboard and open:** create a synthetic party over HTTP, receive deterministic KYC approval, publish a savings product version, then open and fund an account. In CritterWatch, follow `PartyEligible` and `ProductVersionPublished` to Accounts; inspect `AccountOpened` with immutable terms snapshot and Finance's initial GL journal.
2. **End-of-day / end-of-period:** schedule a business date close for `northbank`. Accruals processes eligible accounts, posts interest/fees through Accounts, and Finance consumes the facts to build balanced GL journals and trial balance. At month end, capitalize accrued interest, close the period, and generate statements. CritterWatch shows the service queues, event-store explorers, failed/retried batch work and each projection's completion.
3. **Lifecycle and temporal query:** freeze an account, attempt a withdrawal (rejected without a debit), unfreeze, then query balance as of before and after the freeze. Mark it dormant based on a synthetic inactivity threshold and close only after holds/balance rules pass. Show an audit trail with each action and the as-of date.
4. **Failure, replay and isolation:** stop Finance during close or inject one deterministic accrual failure; see Wolverine retry/error queue and resume after restart. Replay the same batch command and assert no duplicate interest/GL posting. Query a same-numbered account under another bank tenant and show a distinct database and statement.

## Proposed solution layout

```text
src/
  CoreBanking.AppHost/                    # Aspire resource graph and WaitFor dependencies
  CoreBanking.CritterWatchConsole/         # separate operator UI host, own Marten/Postgres DB
  CoreBanking.ServiceDefaults/             # health, telemetry, common host defaults only
  CoreBanking.Contracts/                   # versioned public integration DTOs
  CoreBanking.Party.Api/                   # party onboarding and simulated KYC
  CoreBanking.Products.Service/            # product/rate/fee versions
  CoreBanking.Accounts.Api/                # deposit account lifecycle and sub-ledger
  CoreBanking.Accruals.Service/            # scheduled batch calculations
  CoreBanking.Finance.Service/              # GL, period close and statement projections
  CoreBanking.DemoFixtures/                 # deterministic synthetic party/rule/batch data
 tests/
  CoreBanking.Contracts.Tests/
  CoreBanking.Accounts.Tests/               # lifecycle, holds, as-of and concurrency
  CoreBanking.Accounting.Tests/              # balance invariants and replay
  CoreBanking.IntegrationTests/              # Aspire, tenant databases, Rabbit, outbox/inbox
```

Keep `ServiceDefaults` technical only; no shared persistence/domain libraries. Each service references `Wolverine.CritterWatch` 1.0.1 and has a unique `serviceQueueUri`; all point at the same `consoleQueueUri`. The console project references `CritterWatch` and `WolverineFx.RabbitMQ`, has its own database (not one of the business context stores), and registers the shared control queue. Set `EnableEventStoreExplorer = true` only where its access is appropriately protected. `JASPERFX__LICENSEKEY` is only needed for licensed operator actions; do not require it for read-only monitoring or basic app startup.

## Aspire resource topology

```mermaid
flowchart TB
  AH[CoreBanking AppHost] --> PG[(PostgreSQL server)]
  PG --> P1[(party-northbank)]
  PG --> C1[(products-northbank)]
  PG --> A1[(accounts-northbank)]
  PG --> I1[(accruals-northbank)]
  PG --> F1[(finance-northbank)]
  PG --> CWDB[(critterwatch console DB)]
  PG --> WM[(Wolverine master / coordination DBs)]
  AH --> MQ[(RabbitMQ)]
  AH --> P[Party.Api]
  AH --> C[Products.Service]
  AH --> A[Accounts.Api]
  AH --> I[Accruals.Service]
  AH --> F[Finance.Service]
  AH --> CW[CritterWatchConsole]
  P <--> MQ
  C <--> MQ
  A <--> MQ
  I <--> MQ
  F <--> MQ
  CW <--> MQ
```

AppHost creates PostgreSQL and RabbitMQ using Aspire's PostgreSQL/RabbitMQ hosting integrations. Add one tenant database resource per context per seeded bank; add the configured Wolverine master/coordination database resource(s) as well, and pass the appropriate connection to each service; add a second bank to demonstrate isolation when needed. Aspire's `AddPostgres`, `AddDatabase`, `AddRabbitMQ`, `.WithReference(...)` and `.WaitFor(...)` APIs are shown in the [Fleet.RabbitMq AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs). The CritterWatchConsole is a regular project with its own Postgres database and RabbitMQ references; make it wait for both dependencies, and make monitored projects wait for RabbitMQ and all tenant databases they use. `AddDatabase` provisions the database resource, while Marten's tenant-to-connection mapping and `AddResourceSetupOnStartup()` initialize the store/message schema. This is not a special CritterWatch Aspire resource; the console is project-hosted. One-command local run assumes .NET Aspire and a compatible container runtime.

## Risks, trade-offs, and complexity

- **Very high complexity.** This is a strong reference for system-of-record architecture, but five services, scheduled batches, multi-tenant database provisioning, event-time rules and financial accounting make it a poor first walkthrough for a novice.
- Database-per-tenant is operationally credible but amplifies local provisioning and schema migration work; start with one fake bank and automate tenant bootstrap before multi-bank demos.
- End-of-day runs need idempotent run identities and explicit business dates/time zones. A retry may resume a batch, but must not accrue twice or silently skip an account.
- Balance-as-of event replay can be expensive for long streams; teach snapshots/projections as an optimization without making them the source of truth. Define ordering and correction policies for late postings.
- Product rate version, day-count convention, rounding and capitalization rules must be explicit. This is educational behavior, not bank accounting, tax advice or regulatory reporting.
- KYC/AML is synthetic. Never claim the sample meets legal onboarding requirements or expose identity evidence in the CritterWatch explorer.
- A GL is not automatically correct because it is event-sourced. Test per-currency balancing, source-event uniqueness, period close and reversal/repost workflows.
- Read-only CritterWatch monitoring is free, but licensed operator actions/MCP need a commercial key. Keep `JASPERFX__LICENSEKEY` optional; do not commit it or make it mandatory for clone/run.

## API / documentation notes

Use the authoritative [Wolverine LLM-full guide](https://wolverinefx.net/llms-full.txt) for Wolverine API names: it documents `UseRabbitMq(...).AutoProvision()` for development setup, `.IntegrateWithWolverine()`, `MapWolverineEndpoints()`, the aggregate-handler workflow, Wolverine tenant propagation, and `IMessageBus.ScheduleAsync(message, dueTime)`. Use `opts.Durability.Mode = DurabilityMode.Balanced` with `opts.Policies.AutoApplyTransactions()` for durable service operation. For database-per-tenant Marten, register every tenant with `MultiTenantedDatabases(...).AddSingleTenantDatabase(...)`, set Wolverine's `MainDatabaseConnectionString`, and call `AddResourceSetupOnStartup()`; the master database supports coordination and message storage is initialized across tenant databases. For CritterWatch, use the verified [Fleet.RabbitMq sample service](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/TripService/Program.cs), [console](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/Program.cs), [console project](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/CritterWatchConsole/CritterWatchConsole.csproj), and [AppHost](https://github.com/JasperFx/CritterStackSamples/blob/main/critterwatch/Fleet.RabbitMq/AppHost/Program.cs): package version 1.0.1, shared control queue URI plus per-service queue URI, `EnableEventStoreExplorer`, separate console project/database with Aspire waits. Use Wolverine error queues, not Rabbit-native DLX. `JASPERFX__LICENSEKEY` is only for licensed operator actions. Pin compatible versions and confirm the deployed tenant registry and Aspire database names during implementation.

## Vertical-slice implementation sketch

Build one synthetic bank and one account before adding all close/reporting workflows:

1. Party receives an authenticated HTTP onboarding request; a local rule fixture emits `KycApproved` and `PartyEligible` without transmitting real identity evidence.
2. Products publishes `ProductVersionPublished`; Accounts opens the eligible party's account and appends `AccountOpened` with the immutable product version/rate snapshot.
3. Accounts accepts a deposit command and commits `DepositPosted` plus an outgoing `AccountTransactionPosted` in one Marten/Wolverine transaction.
4. Finance consumes the fact once, writes a balanced GL transaction and updates its trial-balance projection.

Illustrative service configuration (pin package versions and validate the per-tenant Marten registration):

```csharp
builder.Host.UseWolverine(opts =>
{
    opts.Durability.Mode = DurabilityMode.Balanced;
    opts.Policies.AutoApplyTransactions();
    opts.UseRabbitMq(builder.Configuration.GetConnectionString("messaging")!).AutoProvision(); // local dev only

    opts.Services.AddMarten(m =>
    {
        // Load the allowlisted bank-to-connection registry from configuration/secrets.
        m.MultiTenantedDatabases(tenancy =>
        {
            foreach (var tenant in accountTenantDatabases)
                tenancy.AddSingleTenantDatabase(tenant.ConnectionString, tenant.TenantId);
        });
    }).IntegrateWithWolverine(x =>
    {
        x.MainDatabaseConnectionString = builder.Configuration.GetConnectionString("wolverine-master")!;
    });

    opts.AddCritterWatchMonitoring(
        "rabbitmq://queue/critterwatch".ToUri(),
        "rabbitmq://queue/accounts".ToUri()).EnableEventStoreExplorer = true;
});

// Ensures Marten and Wolverine resources are initialized across the configured tenant databases.
builder.Services.AddResourceSetupOnStartup();
```

The CritterWatch registration follows the verified JasperFx service sample; the console is separately hosted. For production, provision Rabbit topology deliberately rather than calling `AutoProvision()`. `AutoApplyTransactions()` and durable Wolverine inbox/outbox behavior support local atomicity; never imply a transaction spans the party, account, accrual and finance databases.

## Contract and operational guardrails

- Do not mutate published product terms; emit a new effective-dated version and preserve the account's opened-on terms snapshot.
- Treat account status transitions as domain decisions. A frozen/dormant/closed account cannot accept a debit unless an explicit permitted operation is modeled.
- Every account sub-ledger posting has stable source-event id, business date, tenant, currency and operation key. Finance enforces one GL transaction per source fact.
- Accrual calculation stores rate version, balance basis, day-count basis, date range, rounding mode and computed amount. A batch replay with the same run id must produce the same result or a visible calculation-version conflict.
- Marten's `FetchStreamAsync(streamId, timestamp: ...)` and `AggregateStreamAsync<T>(streamId, timestamp: ...)` provide point-in-time replay using persisted event timestamps. By default, an event timestamp is its append/record time (it may be overridden on append for imports), not a domain-effective `OccurredAt` value; business-date balances need explicit effective-time semantics and a late/corrected-event policy. See Marten's [time-travel aggregation](https://martendb.io/events/projections/live-aggregates.html), [event querying](https://martendb.io/events/querying.html) and [event metadata](https://martendb.io/events/metadata.html) guides.
- Acceptance tests: duplicate account-opening and posting requests; frozen/dormant/closed lifecycle rules; account balance replay at two dates; product version change after open; repeated daily batch without duplicate credit; month-end capitalization; balanced GL per currency; tenant DB isolation; projection rebuild; Wolverine error-queue recovery.
