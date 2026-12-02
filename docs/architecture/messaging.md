# Messaging architecture

## Ownership and current implementation

Each bounded context owns its endpoints, data, and public message contracts. **Events belong to the publishing BC; commands belong to the consuming/handling BC.** Producers publish only after their local work succeeds. Tenant identity in a body is a routing/consistency field, not an authorization claim: consumers validate it against trusted transport/identity context.

The five contexts are those in proposal 05: Party & Onboarding, Product Catalog, Deposit Accounts, Interest & Fees, and General Ledger & Statements. Statements are part of Finance, not a sixth context.

### Contract ownership and project layout

All projects below live under `src/`; their root namespace equals their assembly/project name. Versioned DTOs use the `.V1` namespace and `V1` suffix. Each message has its own file.

| Bounded context | Contracts assembly | Published events (owned facts) | Consumed commands (owned requests) |
|---|---|---|---|
| Party & Onboarding | `CoreBanking.Party.Contracts` | `PartyEligibleV1`, `PartyIneligibleV1` | `StartOnboardingV1` (contract-only; not currently routed) |
| Product Catalog | `CoreBanking.Products.Contracts` | `ProductVersionPublishedV1`, `ProductRetiredV1` | `PublishProductVersionV1` (contract-only; not currently routed) |
| Deposit Accounts | `CoreBanking.Accounts.Contracts` | `AccountOpened`, `AccountTransactionPostedV1`, `AccountLifecycleChangedV1`, `AccountAccrualPostedV1`; `AccountFrozenV1`, `AccrualRequestedV1`, and `AccrualBasisChangedV1` are defined but not currently routed | `OpenDepositAccountV1` and `PostAccountTransactionV1` (contract-only; not currently routed), `PostAccountAccrualV1`, `CapitalizeInterestV1` |
| Interest & Fees | `CoreBanking.Accruals.Contracts` | `InterestAccruedV1`, `FeeAssessedV1`, `DailyAccrualCompletedV1`, `PeriodCapitalizationCompletedV1` | `RunDailyAccrualV1` |
| General Ledger & Statements | `CoreBanking.Finance.Contracts` | `AccountingPeriodClosedV1`, `StatementAvailableV1` | `CloseAccountingPeriodV1`, `IssueStatementV1`, `ReissueStatementV1`, `EndOfDayRunRequested` |

`CoreBanking.Contracts.Abstractions` is a tiny **message-free shared kernel**: only `ContractSerialization` and the `IIntegrationMessageV1` metadata interface. It shares serialization/version/metadata shape rather than domain models or an inheritable message base. This avoids five divergent compatibility policies without coupling one BC's messages to another. UUIDs and tenant strings remain BCL primitives; authentication, tenant registries and audit propagation remain runtime concerns in ServiceDefaults. There is no `CoreBanking.Contracts` project anymore.

Contract assemblies reference only this kernel and WolverineFx for the public `[MessageIdentity]` attribute (the package containing it); they do not use Wolverine runtime internals, Marten, service models, or other BC contracts. Event producers and consumers reference the **publisher's** assembly; command senders and handlers reference the **consumer's** assembly. The implemented services reference the owner assemblies they publish or consume: Party API uses Party.Contracts; Products Service uses Products.Contracts; Accounts API uses Accounts.Contracts, Party.Contracts and Products.Contracts; Accruals Service uses Accounts.Contracts and Accruals.Contracts; Finance Service uses Accounts.Contracts, Accruals.Contracts and Finance.Contracts. `StartOnboardingV1` remains a contract-only request; Party's current onboarding flow is initiated over its HTTP API.

`EndOfDayRunRequested` is the existing broker-routed Finance job command (`finance.eod`) and is explicitly owned by Finance.Contracts, even though its current sender is Finance's operations endpoint. Its `EndOfDayRunStarted` persistence event stays in Finance.Service. `RejectedBankEnvelope`, account/GL persistence events, and local HTTP request/response types also stay in their services: they are not public integration contracts.

Contract ownership does not imply a delivery route. `StartOnboardingV1`,
`PublishProductVersionV1`, `OpenDepositAccountV1`, and
`PostAccountTransactionV1` are contract-only today. The Products and Accounts
HTTP APIs use service-local messages instead; the matrix below distinguishes
those local paths from broker-routed contracts.

### Producer/consumer matrix

| Producer | Message | Exchange / queue | Consumer | Status |
|---|---|---|---|---|
| Bank clerk | `RegisterParty` HTTP request; Party handler publishes local `RunSyntheticKyc` (`StartOnboardingV1` is not routed) | Party API endpoint → durable local `kyc` queue | Party API | Implemented; tenant-scoped synthetic workflow |
| Product operator | service-local `PublishProductVersion` command; handler publishes `ProductVersionPublishedV1` after commit | Products Service HTTP endpoint → local handler | Products Service | Implemented; no inbound broker command |
| Bank client | Accounts HTTP requests and service-local handlers; public open/transaction command contracts are not routed | Accounts API HTTP endpoints → local handlers | Accounts API | Implemented; no broker hop |
| Accruals scheduler / operations | recurring `ScheduledBankDay` or HTTP `StartDailyAccrual`; handlers dispatch per-product `RunDailyAccrualV1` | durable local scheduling and queues in Accruals Service | Accruals Service | Implemented; explicit New York business date and stable run keys |
| Accruals Service | `PostAccountAccrualV1`, `CapitalizeInterestV1` | `accounts.accruals` | Accounts API | Implemented; durable outbox/inbox and publisher/tenant validation |
| Accounts API | `AccountOpened` | topic `accounts.events.v2`, key `account-opened` → `finance.account-opened` | Finance Service | Implemented; durable outbox/inbox |
| Accounts API | `AccountTransactionPostedV1` | topic `accounts.events.v2`, key `account-transactions` → `finance.account-transactions` | Finance Service | Implemented; durable outbox/inbox |
| Party API | `PartyEligibleV1`, `PartyIneligibleV1` | `party.events` → `accounts.party-eligibility` | Accounts API | Implemented; authenticated durable tenant eligibility read model |
| Products Service | `ProductVersionPublishedV1`, `ProductRetiredV1`, `ProductDisplayMetadataPublishedV1` | `products.events` → `accounts.product-catalog` | Accounts API | Implemented; authenticated durable tenant product read model and local version-label consumer |
| Accounts API | `AccountLifecycleChangedV1`, `AccountAccrualPostedV1` | topic `accounts.events.v2`, keys `account-lifecycle` / `account-accrual` → `accruals.account-events` | Accruals Service | Implemented; tenant and Accounts publisher validated |
| Accruals Service | `InterestAccruedV1`, `FeeAssessedV1`, `DailyAccrualCompletedV1`, `PeriodCapitalizationCompletedV1` | `accruals.events` → `finance.accruals` | Finance Service | Implemented; durable outbox/inbox and Accruals publisher validated |
| Finance operations endpoint / jobs | `EndOfDayRunRequested` | `finance.eod` | Finance Service | Implemented; durable service-identity job command |
| Finance operator | `CloseAccountingPeriodV1` | `finance.period-close` | Finance Service | Implemented; validates completion receipts and fresh balanced trial balance |
| Finance operator | `IssueStatementV1`, `ReissueStatementV1` | `finance.statements` | Finance Service | Implemented; immutable revision stream and asynchronous read model |
| Finance Service | `StatementAvailableV1`, `AccountingPeriodClosedV1` | `finance.events` | Bank client / interested contexts | Implemented publisher; no consumer binding currently configured |

`accruals.account-events` binds `#` to receive all four Accounts fact types.
Finance queues bind only their contract-specific keys: sharing a fanout
exchange previously delivered opening facts to the transaction mapper and
vice versa, correctly triggering fail-closed master quarantine. The versioned
topic exchange avoids redeclaring an existing RabbitMQ fanout exchange with
an incompatible type. Existing `accounts.events` bindings, pending outbox
destinations and quarantined envelopes are not migrated or purged by this
change; retained deployments require an explicit operator drain/migration
plan before retiring the old exchange.

`EndOfDayRunRequested` currently creates a single Finance event-stream audit
record for an accepted job; it is not an end-to-end scheduler or an accrual
orchestrator. Daily accrual is a separate explicit HTTP request handled by
Accruals. For operations walkthroughs, use each service's durable state and
projection watermarks rather than treating the EOD audit record as overall
workflow progress.

### Accrual recurring schedules

Accruals registers one daily recurring message and one month-end-candidate
message per tenant. The shared schedule definitions are every calendar day at
17:00 and 17:05 on dates 28–31 in `America/New_York`; the handler publishes
capitalization only when the occurrence-derived bank date is the month's
actual final date. Daily schedules include weekends. The example has no
holiday calendar or clock fast-forward. Business date and stable run key are
derived from Cronos/Wolverine's occurrence timestamp, not handler wall-clock
time.

The recurring agent stores the pending occurrence in Wolverine's durable
PostgreSQL message store on the Accruals main database, alongside its
recurring-message tracking row. The validated restart probe and DST/calendar
dispatch evidence are recorded in
[E5 late corrections and deterministic time](../validation/e5-late-corrections.md).

## Exchange and queue topology

The Accounts API listens on `accounts` and consumes from `accounts.party-eligibility`, `accounts.product-catalog`, and `accounts.accruals`. It publishes account facts to topic `accounts.events.v2`, with contract-specific Finance bindings and the Accruals `#` binding described above. Products publishes `ProductVersionPublishedV1`, `ProductRetiredV1`, and `ProductDisplayMetadataPublishedV1` on `products.events`, bound to `accounts.product-catalog`; Party publishes eligibility facts on `party.events`, bound to `accounts.party-eligibility`. Accruals consumes `accruals.account-events`, sends account commands to `accounts.accruals`, and publishes accrual facts on `accruals.events`, bound to `finance.accruals`. Finance consumes the account and accrual queues, control queues `finance.period-close` / `finance.statements`, and `finance.eod`; it publishes close/statement facts on `finance.events`, which currently has no consumer binding. The `accounts`, `products`, `party`, `accruals`, and `finance` control queues also serve their respective CritterWatch connections.

Queue consumers use durable inboxes and service-specific envelope mappers that validate transport publisher identity and tenant provenance before tenant routing. Invalid ingress is quarantined or moved to the configured Wolverine error queue, not routed to a fallback tenant. Each service uses RabbitMQ `AutoProvision()` for local development and `.DisableDeadLetterQueueing()` to disable native Rabbit dead-letter queueing. The AppHost provisions a shared development broker; its local shared-vhost credentials are not per-bank ACL isolation. All routes in the matrix are registered by the checked-in services; `StartOnboardingV1` and the `finance.events` consumer side are not routed. Provision exchanges and bindings deliberately outside local development.

## Contract and metadata policy

New integration messages use `CoreBanking.<Owner>.Contracts.V1` and the `V1` type suffix. Breaking schema/semantic changes introduce V2 in the owner's `.V2` namespace; additive optional fields remain compatible with V1. This **supersedes** the former shared `CoreBanking.Contracts[.V1]` ownership convention.

The namespace migration is **not a wire rename**. Wolverine defaults message identity to the full CLR name, and its public `Wolverine.Attributes.MessageIdentityAttribute` overrides that alias (verified against [the official documentation](https://wolverinefx.net/llms-full.txt), message identity/versioning sections, and installed WolverineFx 6.51.1 XML documentation). Every migrated contract explicitly pins its original identity:

- `CoreBanking.Accounts.Contracts.AccountOpened` → `CoreBanking.Contracts.AccountOpened`.
- Each `CoreBanking.<Owner>.Contracts.V1.<Message>V1` → `CoreBanking.Contracts.V1.<Message>V1` (including currently unrouted DTOs).
- `CoreBanking.Finance.Contracts.EndOfDayRunRequested` → `CoreBanking.Finance.Service.EndOfDayRunRequested`.

Existing constructors, JSON fields, queue/exchange routing and content-version semantics are unchanged. Finance's ingress mappers still deserialize the owner DTO, validate trusted transport/tenant metadata, and quarantine failures as service-local `RejectedBankEnvelope` before tenant inbox selection. There are no CLR-full-name allowlists to rename in these mappers; any future wire-type allowlist must use the pinned alias, not `typeof(...).FullName`. Compatibility tests construct actual Wolverine envelopes to verify **every** old wire alias, not only attribute text.

Contracts use UUIDs for entity/source identifiers, canonical tenant strings, ISO currencies, and `DateOnly` business dates. New V1 messages implement `IIntegrationMessageV1`, require tenant/correlation constructor parameters, and carry `ContractVersion=1`. Legacy `AccountOpened` and the E11 job command retain Wolverine envelope correlation rather than introducing wire-body fields. The 28-message ownership ledger and all five assemblies are covered by round-trip/additive-evolution tests; architecture tests enforce complete ownership, namespace alignment, dependency isolation and a message-free kernel. Contract ownership does not by itself imply that a DTO is emitted or routed; the matrix above distinguishes current routes from contract-only messages.

Wolverine envelope metadata is authoritative for tenant, correlation, and actor context. New commands are directed requests to the owning service; past-tense events are emitted only for committed outcomes. Never publish Marten event classes or sensitive identity/KYC data.

## Delivery, errors and idempotency

All five context services configure Wolverine durability, durable inbox/outbox
processing, automatic transaction application, and disable native RabbitMQ
dead-letter queueing. Party's `kyc` queue and Accruals' local queues are durable.
Retries are exception-specific, not a blanket policy: selected database,
timeout, and concurrency exceptions retry with 50/200/500 ms cooldowns before
moving to Wolverine's error queue. Finance additionally retries its configured
development fault and existing-stream collision; Accruals retries its configured
development fault. Unknown-tenant and rejected-envelope policies move directly
to the error queue. These policies are configured in each service's
[Accounts](../../src/CoreBanking.Accounts.Service/Program.cs),
[Finance](../../src/CoreBanking.Finance.Service/Program.cs),
[Accruals](../../src/CoreBanking.Accruals.Service/Program.cs),
[Party](../../src/CoreBanking.Party.Service/Program.cs), and
[Products](../../src/CoreBanking.Products.Service/Program.cs) `Program.cs`. Native RabbitMQ
dead-lettering is disabled as this sample's explicit policy; this does not assert
that RabbitMQ dead-letter exchanges are universally incompatible with Wolverine.

Use stable idempotency keys at each boundary: `(tenant, command id/operation key)` for commands; `SourceEventId` for facts posted into Accounts/Finance; `(tenant, business date, accrual run id, product version)` for accrual batches; and `(tenant, account, statement id, period start, period end)` for statement issuance. A consumer records its idempotency result in the same local transaction as its state change. Redelivery/replay must not create duplicate postings, interest, fees, or statements. A Wolverine inbox deduplicates transport deliveries but does not replace business-level source-event keys.
