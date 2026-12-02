# Core banking context map

This map describes the service boundaries and routes currently composed by the
local Aspire AppHost. It is an implementation map, not a target-state design.
The example uses synthetic data only; it is not production banking or a
regulatory/compliance implementation.

## Contexts and ownership

```mermaid
flowchart LR
    Party["Party<br/>HTTP: 18085"] -->|"PartyEligibleV1 / PartyIneligibleV1<br/>party.events → accounts.party-eligibility"| Accounts["Accounts<br/>HTTP: 18081"]
    Products["Products<br/>HTTP: 18086"] -->|"ProductVersionPublishedV1 / ProductRetiredV1 / ProductDisplayMetadataPublishedV1<br/>products.events → accounts.product-catalog"| Accounts
    Accounts -->|"AccountOpened / AccountTransactionPostedV1<br/>accounts.events.v2 (contract-specific topic keys) → finance.account-opened / finance.account-transactions"| Finance["Finance<br/>HTTP: 18082"]
    Accounts -->|"AccountOpened, transaction, lifecycle and accrual facts<br/>accounts.events.v2 (# binding) → accruals.account-events"| Accruals["Accruals<br/>HTTP: 18087"]
    Accruals -->|"PostAccountAccrualV1 / CapitalizeInterestV1<br/>accounts.accruals"| Accounts
    Accruals -->|"interest, fee and completion facts<br/>accruals.events → finance.accruals"| Finance
    Finance -.->|"finance.events<br/>publisher configured; no consumer binding"| BankClients["No current consumer"]
```

| Context | Responsibility and API/message role |
| --- | --- |
| **Party** | Owns synthetic party registration, profile/onboarding state and the synthetic KYC workflow. Its HTTP API accepts the registration and workflow requests; KYC work also uses a durable local `kyc` queue. It publishes `PartyEligibleV1` and `PartyIneligibleV1` for Accounts. |
| **Products** | Owns deposit-product terms and effective-dated versions. Its HTTP API supports product definition, publication and retirement. It publishes `ProductVersionPublishedV1` and `ProductRetiredV1`; Accounts consumes these into its tenant-local catalog/eligibility view. |
| **Accounts** | Owns deposit accounts, account servicing and account-side balance/read models. Its authenticated HTTP API opens and services accounts. It consumes Party eligibility, Products catalog facts, and Accruals account commands. It publishes account-opened, transaction, lifecycle and posted-accrual facts to Finance and/or Accruals as configured. |
| **Accruals** | Owns synthetic interest and fee accrual processing and its recurring daily/month-end-candidate schedules. It consumes account facts, directs `PostAccountAccrualV1` and `CapitalizeInterestV1` to Accounts, and publishes interest, fee and completion facts for Finance. This schedule is not an end-of-day orchestration. |
| **Finance** | Owns general-ledger postings, trial balance, accounting-period close, statements and Finance job audit state. It consumes account and accrual facts and handles `CloseAccountingPeriodV1`, `IssueStatementV1`, `ReissueStatementV1` and `EndOfDayRunRequested` on its period-close, statement and EOD-job queues. It publishes `AccountingPeriodClosedV1` and `StatementAvailableV1`, but no consumer binding for `finance.events` is currently configured. Statements are part of Finance, not a separate context. |

Events belong to their publishing context; commands belong to the context that
handles them. The context-owned contract assemblies and current producer /
consumer matrix are listed in [Messaging architecture](messaging.md). A
contract's existence alone does not mean it is currently routed.

## Persistence and tenant boundary

Each context has its own Marten configuration and its own PostgreSQL logical
database for each configured bank. In the local AppHost, those databases share
one PostgreSQL server resource; they are not a shared cross-context business
database. The AppHost also provisions a context-specific `*-master` database
for Wolverine/Marten infrastructure. Tenant business data is mapped to that
context's bank database, with no business default database or automatic
tenant creation.

The current local tenants are `demobank` and `harborcu`. For example, Accounts
uses `accounts-demobank` and `accounts-harborcu`; Finance uses
`finance-demobank` and `finance-harborcu`. Party, Products and Accruals have
their own corresponding per-bank databases as well. The same canonical tenant
registry supplies each context's database mapping. See the [README tenant
provisioning table](../../README.md#two-bank-tenancy-and-local-provisioning)
and the [Party](../../src/CoreBanking.Party.Service/Persistence/MartenConfiguration.cs),
[Products](../../src/CoreBanking.Products.Service/Persistence/MartenConfiguration.cs),
[Accounts](../../src/CoreBanking.Accounts.Service/Persistence/MartenConfiguration.cs),
[Accruals](../../src/CoreBanking.Accruals.Service/Persistence/MartenConfiguration.cs)
and [Finance](../../src/CoreBanking.Finance.Service/Persistence/MartenConfiguration.cs)
Marten configurations.

## Broker boundary

RabbitMQ is the asynchronous boundary between the services. The AppHost
composes a shared development broker and provisions distinct service
connections; Wolverine's configured durable inboxes/outboxes and per-service
envelope mappers route the listed messages and validate publisher and tenant
provenance before tenant persistence is selected. Tenant identity in a message
is routing/consistency data, not an authorization credential.

The local broker uses a shared vhost and is not configured with per-bank queue
ACL isolation. Do not interpret the service identities or tenant validation as
a production broker security boundary. Current exchange/queue bindings are
summarized in the diagram and fully enumerated in
[Messaging architecture](messaging.md). Finance's EOD command currently
records a Finance job/audit event; it does not coordinate an end-to-end close
or trigger Accruals. Daily accrual is separately scheduled and handled by
Accruals.

## Identity, hosting and monitoring

- **Keycloak** hosts the two disposable local bank realms. The services use
  their configured bank issuers and trusted tenant registry for JWT
  authentication and authorization; the canonical bank tenant is resolved
  from validated identity and checked against tenant-scoped requests. Finance
  also validates the realm-specific service identity used for an EOD request.
  Realm names are not assumed to be tenant IDs.
- **.NET Aspire AppHost** composes the services, PostgreSQL, RabbitMQ,
  Keycloak and CritterWatch console for local development, configures
  readiness dependencies and exposes the HTTP endpoints listed above.
  AppHost and the resource composition are in
  [`CoreBanking.AppHost/Program.cs`](../../src/CoreBanking.AppHost/Program.cs).
- **CritterWatch** has its own local database and RabbitMQ connection. Each
  context service configures monitoring through the `critterwatch` control
  queue and enables event-store exploration; the console consumes its
  monitoring queue ([console composition](../../src/CoreBanking.CritterWatchConsole/Program.cs)).
  The read-only monitoring path can start without a license.
  Licensed operator actions are optional and are not demonstrated or claimed
  by this map.

The implemented local composition and message contracts are source-checked
facts. Production deployment, per-bank broker ACLs, commercial CritterWatch
actions, broader EOD orchestration, and regulatory controls are outside this
map and are not asserted as implemented.
