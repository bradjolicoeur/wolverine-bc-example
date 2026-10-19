# Messaging architecture

## Ownership and current implementation

Each bounded context owns its endpoints and data; messages describe integration facts or direct commands, not shared domain objects. Producers publish only after their local work succeeds. Tenant identity in a body is a routing/consistency field, not an authorization claim: consumers validate the tenant against trusted transport/identity context.

| Producer | Message | Exchange / queue | Consumer | Status |
|---|---|---|---|---|
| Bank client | `StartOnboardingV1` | Party API HTTP endpoint | Party API | Planned; local directed command, no broker hop |
| Product operator | `PublishProductVersionV1` | Products Service HTTP endpoint | Products Service | Planned; local directed command, no broker hop |
| Bank client | `OpenDepositAccountV1`, `PostAccountTransactionV1` | Accounts API HTTP endpoints | Accounts API | Planned; local directed commands, no broker hop |
| Accruals Service | `CapitalizeInterestV1` | planned `accruals.commands` → planned `accounts.capitalization` | Accounts API | Planned |
| Scheduler / operations | `RunDailyAccrualV1` | planned `accruals.commands` | Accruals Service | Planned |
| Finance operator / close process | `CloseAccountingPeriodV1`, `IssueStatementV1` | planned `finance.commands` | Finance Service | Planned |
| Accounts API | `AccountOpened` | `accounts.events` → `finance.account-opened` | Finance Service | Implemented; current only published integration message |
| Accounts API | `AccountTransactionPostedV1` | `accounts.events` → planned `finance.account-transactions` | Finance Service | Planned |
| Party API | `PartyEligibleV1` | planned `party.events` → planned `accounts.party-eligible` | Accounts API | Planned |
| Products Service | `ProductVersionPublishedV1` | planned `products.events` → planned `accounts.product-version-published` | Accounts API | Planned |
| Accounts API | `AccountFrozenV1` | planned `accounts.events` → planned `finance.account-frozen` | Finance Service | Planned |
| Accounts API | `AccrualRequestedV1` | planned `accounts.events` → planned `accruals.requests` | Accruals Service | Planned |
| Accounts API | `AccrualBasisChangedV1` | planned `accounts.events` → planned `accruals.basis-changed` | Accruals Service | Planned |
| Accruals Service | `InterestAccruedV1`, `FeeAssessedV1` | planned `accruals.events` → planned `accounts.accrual-results` | Accounts API | Planned |
| Accruals Service | `DailyAccrualCompletedV1`, `PeriodCapitalizationCompletedV1` | planned `accruals.events` → planned `finance.accrual-completions` | Finance Service | Planned |
| Finance Service | `StatementAvailableV1`, `AccountingPeriodClosedV1` | planned `finance.events` | Bank client / interested contexts | Planned |

## Exchange and queue topology

The Accounts API currently listens on queue `accounts`. It publishes `AccountOpened` to exchange `accounts.events` and declares/binds queue `finance.account-opened` to that exchange. Finance listens on both `finance` and `finance.account-opened`; the latter has a tenant-envelope mapper. Both services currently call RabbitMQ `AutoProvision()` for development provisioning and `.DisableDeadLetterQueueing()` to disable native Rabbit dead-letter queueing. The AppHost provisions the shared RabbitMQ broker.

Current queue ownership is `accounts` → Accounts API, `finance` → Finance Service, and `finance.account-opened` → Finance Service as the Accounts event subscription. The `finance` and `accounts` queues currently have no additional contract-specific producer binding in the checked-in service registrations. Planned topology assigns `party` / `party.events` to Party API, `products` / `products.events` to Products Service, `accruals` / `accruals.events` to Accruals Service, and `finance.events` to Finance Service. Planned command queues and further event subscriptions appear in the matrix; none is provisioned by current code. Treat all planned routes as design, not running flows. Provision exchanges and bindings deliberately outside local development.

## Contract and metadata policy

New integration messages use the `CoreBanking.Contracts.V1` namespace and the `V1` type suffix. A breaking schema or semantic change creates a V2 type in `CoreBanking.Contracts.V2`; additive optional fields remain compatible with V1. `AccountOpened` is the legacy V1 identity: its CLR type, namespace, constructor and existing JSON properties are preserved to keep current publisher/consumer routing and wire shape stable. Do not apply Wolverine `[MessageIdentity]` or rename the type without an explicit migration plan. Contracts use UUIDs for entity/source identifiers, canonical tenant strings, ISO currency codes, and `DateOnly` for business dates. V1 messages carry `TenantId`, `CorrelationId` and `ContractVersion=1`; legacy `AccountOpened` correlation is carried by Wolverine envelope metadata.

Wolverine envelope metadata is authoritative for tenant, correlation, and actor context. New commands are directed requests to the owning service; past-tense events are emitted only for committed outcomes. Never publish Marten event classes or sensitive identity/KYC data.

## Delivery, errors and idempotency

Accounts and Finance currently configure balanced Wolverine durability, durable inbox/outbox/local queue policies, automatic transaction application, and disable native Rabbit dead-letter queueing. Finance routes unknown or rejected tenant exceptions to Wolverine's error queue. The broader retry/error policy is still being implemented under E7-S2: configure bounded retries for transient failures, then retain exhausted messages in the Wolverine error queue for operator inspection and replay. Avoid describing Rabbit native DLX as universally incompatible; disabling it is this sample's explicit policy, following Fleet.RabbitMq.

Use stable idempotency keys at each boundary: `(tenant, command id/operation key)` for commands; `SourceEventId` for facts posted into Accounts/Finance; `(tenant, business date, accrual run id, product version)` for accrual batches; and `(tenant, account, statement id, period start, period end)` for statement issuance. A consumer records its idempotency result in the same local transaction as its state change. Redelivery/replay must not create duplicate postings, interest, fees, or statements. A Wolverine inbox deduplicates transport deliveries but does not replace business-level source-event keys.
