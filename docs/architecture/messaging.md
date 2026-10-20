# Messaging architecture

## Ownership and current implementation

Each bounded context owns its endpoints, data, and public message contracts. **Events belong to the publishing BC; commands belong to the consuming/handling BC.** Producers publish only after their local work succeeds. Tenant identity in a body is a routing/consistency field, not an authorization claim: consumers validate it against trusted transport/identity context.

The five contexts are those in proposal 05: Party & Onboarding, Product Catalog, Deposit Accounts, Interest & Fees, and General Ledger & Statements. Statements are part of Finance, not a sixth context.

### Contract ownership and project layout

All projects below live under `src/`; their root namespace equals their assembly/project name. Versioned DTOs use the `.V1` namespace and `V1` suffix. Each message has its own file.

| Bounded context | Contracts assembly | Published events (owned facts) | Consumed commands (owned requests) |
|---|---|---|---|
| Party & Onboarding | `CoreBanking.Party.Contracts` | `PartyEligibleV1`, `PartyIneligibleV1` | `StartOnboardingV1` |
| Product Catalog | `CoreBanking.Products.Contracts` | `ProductVersionPublishedV1` | `PublishProductVersionV1` |
| Deposit Accounts | `CoreBanking.Accounts.Contracts` | `AccountOpened`, `AccountFrozenV1`, `AccountTransactionPostedV1`, `AccrualRequestedV1`, `AccrualBasisChangedV1` | `OpenDepositAccountV1`, `PostAccountTransactionV1`, `CapitalizeInterestV1` |
| Interest & Fees | `CoreBanking.Accruals.Contracts` | `InterestAccruedV1`, `FeeAssessedV1`, `DailyAccrualCompletedV1`, `PeriodCapitalizationCompletedV1` | `RunDailyAccrualV1` |
| General Ledger & Statements | `CoreBanking.Finance.Contracts` | `AccountingPeriodClosedV1`, `StatementAvailableV1` | `CloseAccountingPeriodV1`, `IssueStatementV1`, `EndOfDayRunRequested` |

`CoreBanking.Contracts.Abstractions` is a tiny **message-free shared kernel**: only `ContractSerialization` and the `IIntegrationMessageV1` metadata interface. It shares serialization/version/metadata shape rather than domain models or an inheritable message base. This avoids five divergent compatibility policies without coupling one BC's messages to another. UUIDs and tenant strings remain BCL primitives; authentication, tenant registries and audit propagation remain runtime concerns in ServiceDefaults. There is no `CoreBanking.Contracts` project anymore.

Contract assemblies reference only this kernel and WolverineFx for the public `[MessageIdentity]` attribute (the package containing it); they do not use Wolverine runtime internals, Marten, service models, or other BC contracts. Event producers and consumers reference the **publisher's** assembly; command senders and handlers reference the **consumer's** assembly. Currently Party API references Party.Contracts, Accounts API references Accounts.Contracts and Party.Contracts; Finance Service references Accounts.Contracts for ingress and Finance.Contracts for its EOD command. CritterWatch Console needs no contract reference. Party API is implemented; Products/Accruals assemblies define planned boundaries whose services are not implemented yet.

`EndOfDayRunRequested` is the existing broker-routed Finance job command (`finance.eod`) and is explicitly owned by Finance.Contracts, even though its current sender is Finance's operations endpoint. Its `EndOfDayRunStarted` persistence event stays in Finance.Service. `RejectedBankEnvelope`, account/GL persistence events, and local HTTP request/response types also stay in their services: they are not public integration contracts.

### Producer/consumer matrix

| Producer | Message | Exchange / queue | Consumer | Status |
|---|---|---|---|---|
| Bank clerk | local `RegisterParty` / `RunSyntheticKyc` (integration `StartOnboardingV1` reserved) | Party API HTTP endpoint → durable local `kyc` queue | Party API | Implemented; tenant-scoped synthetic workflow |
| Product operator | `PublishProductVersionV1` | Products Service HTTP endpoint | Products Service | Planned; local directed command, no broker hop |
| Bank client | `OpenDepositAccountV1`, `PostAccountTransactionV1` | Accounts API HTTP endpoints | Accounts API | Planned; local directed commands, no broker hop |
| Accruals Service | `CapitalizeInterestV1` | planned `accruals.commands` → planned `accounts.capitalization` | Accounts API | Planned |
| Scheduler / operations | `RunDailyAccrualV1` | planned `accruals.commands` | Accruals Service | Planned |
| Finance operator / close process | `CloseAccountingPeriodV1`, `IssueStatementV1` | planned `finance.commands` | Finance Service | Planned |
| Finance operations endpoint / jobs | `EndOfDayRunRequested` | `finance.eod` | Finance Service | Implemented; durable service-identity job command |
| Accounts API | `AccountOpened` | `accounts.events` → `finance.account-opened` | Finance Service | Implemented; durable outbox/inbox |
| Accounts API | `AccountTransactionPostedV1` | `accounts.events` → planned `finance.account-transactions` | Finance Service | Planned |
| Party API | `PartyEligibleV1`, `PartyIneligibleV1` | `party.events` → `accounts.party-eligibility` | Accounts API | Implemented; authenticated durable tenant eligibility read model |
| Products Service | `ProductVersionPublishedV1` | planned `products.events` → planned `accounts.product-version-published` | Accounts API | Planned |
| Accounts API | `AccountFrozenV1` | planned `accounts.events` → planned `finance.account-frozen` | Finance Service | Planned |
| Accounts API | `AccrualRequestedV1` | planned `accounts.events` → planned `accruals.requests` | Accruals Service | Planned |
| Accounts API | `AccrualBasisChangedV1` | planned `accounts.events` → planned `accruals.basis-changed` | Accruals Service | Planned |
| Accruals Service | `InterestAccruedV1`, `FeeAssessedV1` | planned `accruals.events` → planned `accounts.accrual-results` | Accounts API | Planned |
| Accruals Service | `DailyAccrualCompletedV1`, `PeriodCapitalizationCompletedV1` | planned `accruals.events` → planned `finance.accrual-completions` | Finance Service | Planned |
| Finance Service | `StatementAvailableV1`, `AccountingPeriodClosedV1` | planned `finance.events` | Bank client / interested contexts | Planned |

## Exchange and queue topology

The Accounts API currently listens on queue `accounts`. It publishes `AccountOpened` to exchange `accounts.events` and declares/binds queue `finance.account-opened` to that exchange. Finance listens on `finance`, `finance.account-opened`, and `finance.eod`; the latter two have distinct tenant/service-identity envelope mappers. All three services currently call RabbitMQ `AutoProvision()` for development provisioning and `.DisableDeadLetterQueueing()` to disable native Rabbit dead-letter queueing. The AppHost provisions the shared RabbitMQ broker.

Current queue ownership is `accounts` → Accounts API, `finance` → Finance Service, `finance.account-opened` → Finance Service as the Accounts event subscription, and `finance.eod` → Finance Service as the EOD job inbox. The `finance` and `accounts` queues currently have no additional contract-specific producer binding in the checked-in service registrations. Party owns the `party` control queue and durable local `kyc` queue, and publishes both eligibility contracts to `party.events` → `accounts.party-eligibility`. Accounts requires broker-validated `party-service` identity and tenant/issuer/actor/publisher consistency before selecting a tenant inbox. Invalid ingress is quarantined in Accounts master storage; the control queue cannot supply a trusted eligibility identity marker. Planned topology assigns `products` / `products.events` to Products Service, `accruals` / `accruals.events` to Accruals Service, and `finance.events` to Finance Service. Planned command queues and further event subscriptions appear in the matrix; none is provisioned by current code. Treat all planned routes as design, not running flows. Provision exchanges and bindings deliberately outside local development.

## Contract and metadata policy

New integration messages use `CoreBanking.<Owner>.Contracts.V1` and the `V1` type suffix. Breaking schema/semantic changes introduce V2 in the owner's `.V2` namespace; additive optional fields remain compatible with V1. This **supersedes** the former shared `CoreBanking.Contracts[.V1]` ownership convention.

The namespace migration is **not a wire rename**. Wolverine defaults message identity to the full CLR name, and its public `Wolverine.Attributes.MessageIdentityAttribute` overrides that alias (verified against [the official documentation](https://wolverinefx.net/llms-full.txt), message identity/versioning sections, and installed WolverineFx 6.51.1 XML documentation). Every migrated contract explicitly pins its original identity:

- `CoreBanking.Accounts.Contracts.AccountOpened` → `CoreBanking.Contracts.AccountOpened`.
- Each `CoreBanking.<Owner>.Contracts.V1.<Message>V1` → `CoreBanking.Contracts.V1.<Message>V1` (including currently unrouted DTOs).
- `CoreBanking.Finance.Contracts.EndOfDayRunRequested` → `CoreBanking.Finance.Service.EndOfDayRunRequested`.

Existing constructors, JSON fields, queue/exchange routing and content-version semantics are unchanged. Finance's ingress mappers still deserialize the owner DTO, validate trusted transport/tenant metadata, and quarantine failures as service-local `RejectedBankEnvelope` before tenant inbox selection. There are no CLR-full-name allowlists to rename in these mappers; any future wire-type allowlist must use the pinned alias, not `typeof(...).FullName`. Compatibility tests construct actual Wolverine envelopes to verify **every** old wire alias, not only attribute text.

Contracts use UUIDs for entity/source identifiers, canonical tenant strings, ISO currencies, and `DateOnly` business dates. New V1 messages implement `IIntegrationMessageV1`, require tenant/correlation constructor parameters, and carry `ContractVersion=1`. Legacy `AccountOpened` and the E11 job command retain Wolverine envelope correlation rather than introducing wire-body fields. The 23-message ownership ledger and all five assemblies are covered by round-trip/additive-evolution tests; architecture tests enforce complete ownership, namespace alignment, dependency isolation and a message-free kernel.

Wolverine envelope metadata is authoritative for tenant, correlation, and actor context. New commands are directed requests to the owning service; past-tense events are emitted only for committed outcomes. Never publish Marten event classes or sensitive identity/KYC data.

## Delivery, errors and idempotency

Accounts and Finance currently configure balanced Wolverine durability, durable inbox/outbox/local queue policies, automatic transaction application, and disable native Rabbit dead-letter queueing. Finance routes unknown or rejected tenant exceptions to Wolverine's error queue. The broader retry/error policy is still being implemented under E7-S2: configure bounded retries for transient failures, then retain exhausted messages in the Wolverine error queue for operator inspection and replay. Avoid describing Rabbit native DLX as universally incompatible; disabling it is this sample's explicit policy, following Fleet.RabbitMq.

Use stable idempotency keys at each boundary: `(tenant, command id/operation key)` for commands; `SourceEventId` for facts posted into Accounts/Finance; `(tenant, business date, accrual run id, product version)` for accrual batches; and `(tenant, account, statement id, period start, period end)` for statement issuance. A consumer records its idempotency result in the same local transaction as its state change. Redelivery/replay must not create duplicate postings, interest, fees, or statements. A Wolverine inbox deduplicates transport deliveries but does not replace business-level source-event keys.
