# Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.

## Core Context

Agent Architect initialized as Lead / Solution Architect.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings



## 2026-10-19 — Candidate domain proposals

- Produced three Critter Stack domain proposals (food delivery, cold-chain logistics, community theatre ticketing), each with explicit service-owned PostgreSQL/Marten boundaries, integration contracts, tenant flow, Aspire topology and concrete operational walkthroughs.
- Recommendation: multi-tenant food delivery best balances broad feature coverage and approachable bounded contexts; theatre ticketing is the clearer concurrency-focused alternate, while cold-chain logistics is a higher-complexity resilience sample.
- Verified against `https://wolverinefx.net/llms-full.txt`: `UseRabbitMq(...).AutoProvision()`, `MapWolverineEndpoints()`, Marten `.IntegrateWithWolverine()`, aggregate-handler / `[WriteAggregate]` workflow, Wolverine envelope tenant propagation (`Envelope.TenantId`, `IMessageBus.TenantId`, `IMessageContext.TenantId`), and CritterWatch-oriented broker/listener health signals. `AutoProvision()` is development-only.
- Wolverine docs identify broker-health probes and listener-health data for dashboards such as CritterWatch, but public source reviewed here did not establish CritterWatch package/license/hosting/bootstrap details or specific Marten dashboard capabilities; keep those as verify items rather than inventing setup APIs.
📌 Team update (2026-10-19T16:20:00-04:00): E0 walking skeleton completed and verified; next are E1 (database-per-tenant with a second tenant) and E11 (identity).
Convention: one Wolverine endpoint/handler per file with its request/response contracts and validators (Features/ folder); shared integration events stay in CoreBanking.Contracts.

📌 Team update (2026-10-19T20:58:07Z): E1 complete: HarborCU database-per-tenant isolation, validated issuer→tenant resolution, and pre-inbox ingress quarantine; two cold runs passed 48/48 with clean shutdown.


## 2026-10-19 — E7-S1 versioned inter-context contracts

- Added V1 command/event DTOs for party, product, account, accrual, period, and statement workflows, plus shared serialization options. New contracts carry tenant and correlation IDs and use UUID entity/source identifiers and `DateOnly` business dates where applicable.
- Kept existing `CoreBanking.Contracts.AccountOpened` identity, constructor and wire properties unchanged; established namespace/type-name versioning for new messages and recorded the migration policy in `.squad/decisions/inbox/architect-e7-contracts.md`.
- Added pure xUnit v3 compatibility tests for legacy AccountOpened wire shape, round-trip metadata, additive unknown-field evolution, and forbidden persistence/domain references. Documented current versus planned RabbitMQ topology, error queues, and idempotency keys; ticked only E7-S1.
- Validation: contracts tests passed (5/5); `dotnet build CoreBanking.slnx` passed with 0 warnings and 0 errors. No service source changes were needed.

📌 Team update (2026-10-20T10:40:00-04:00): Accepted contract-ownership directive: use per-BC contracts assemblies; events belong to their publishing context and commands to their consuming/handling context. This supersedes the shared CoreBanking.Contracts ownership convention. E11 is done; this refactor is next. — decided by Brad Jolicoeur

## 2026-10-20 — Per-BC contract ownership refactor

- Implemented Brad's accepted publisher-owns-events / consumer-owns-commands directive, superseding my earlier shared CoreBanking.Contracts convention. Added Party, Products, Accounts, Accruals and Finance contracts assemblies using the five actual proposal contexts; Finance includes statements. All 22 existing public message types are covered by an explicit ownership ledger and docs/architecture/messaging.md table.
- Replaced the shared project with message-free CoreBanking.Contracts.Abstractions (ContractSerialization and IIntegrationMessageV1 only). No shared base-message DTO, service dependencies, Marten references or inter-BC contract references. WolverineFx is used only for its public MessageIdentity attribute.
- Verified Wolverine's full-name default and MessageIdentity override in official llms-full.txt and installed 6.51.1 XML; pinned all existing wire aliases, including AccountOpened and E11 EndOfDayRunRequested. Constructors/JSON bodies/routing unchanged; Finance references Accounts events plus Finance commands. Kept EndOfDayRunStarted and RejectedBankEnvelope service-local.
- Updated README, messaging architecture, proposal, implementation-plan assumptions/E7-S1/conventions and my charter. Recorded decisions/inbox/architect-contract-ownership.md; did not change decisions.md or commit.
- Validation: full no-incremental solution rebuild 0 warnings/errors; 50/50 contracts tests; final two consecutive cold Aspire suites 102/102 and 102/102, no skipped tests or weakened assertions; podman ps -a empty. Port 18080 and container inventory checked before runtime; no unrelated processes killed.
- Operational learning: do not run a no-incremental solution build against live Aspire test output directories. One overlapping validation attempt lost copied realm fixtures (FileNotFoundException); sequential cold reruns both passed without source/test-assertion changes. Keep build and runtime suite verification sequential.

📌 Team update (2026-10-20T12:15:00-04:00): E2 is complete: Party onboarding and synthetic KYC, async eligibility projection, Accounts fail-closed opening, tenant/provenance protections, and deterministic Aspire fixtures are verified. Acceptance: build 0 warnings/errors, contracts 53/53, two cold runs 127/127. Next: E3 (Product Catalog and immutable versions).

## 2026-11-04 — Portal read models and operations design

- Produced `docs/plans/07-portal-read-models-and-operations-spec.md` against actual Party/Products/Accounts/Accruals/Finance, BFF and realm-fixture code; no production/test changes or commit.
- Proposed Party-local minimal transaction-maintained directory (mutable profile data is not replayable from streams); Products async all-status snapshot and additive new metadata event; Accounts inline slim account directory, tenant-unique issued four-digit demo references and message-fed local product labels; BFF composes one Party-summary HTTP read without propagating mutable names. Finance statement-period list reuses its async single-stream statement documents, not a needless multi-stream rollup.
- Verified no human finance role exists: use ops for Finance writes/read-back, auditor read-only. Spec adds explicit BFF allowlist/client/query/CSRF/replay handling and keeps month-end absent outside Development at both layers. Existing EOD records only a start, and existing forwarding drops Location; neither supports fabricated process completion.
- Added concrete Finance receipt-readiness and Accruals finite-source input-evidence read designs, since a queued daily run and max observed version cannot prove input delivery or completion. Historical October 2026 fixture should use resumable real HTTP flows, canonical capitalization period ID, deterministic keys/IDs and replication barriers before input-locking batches. Existing Finance HTTP fixture is test-local, not a runtime cross-context seed.
- StatementIssuance already filters deposit-liability legs and negates journal signs; UI must not invert/group again or invent opening/running balances. Separate persistent browser profiles are the simplest secure role-window model for the current one-cookie/server-ticket BFF.
- Recorded proposal and ordered slices in decisions/inbox/architect-portal-read-models.md. Brad questions: Finance-role separation, four-digit capacity, additional statement balance/history requirements, and historical setup cost/date. Validated saved specification references/coverage and unchanged src/tests scope; documentation-only, no runtime suite needed.

## 2026-11-04 — Accepted spec 07 decisions and statement-balance artifact design

- Read Brad's accepted decisions (816de763), event-versioning skill and Finance ledger/StatementIssuance/StatementArtifact/projection code; updated spec 07 only. No src/tests edits or commit.
- New Finance revisions snapshot optional `Balances { OpeningBalance, ClosingBalance, CalculationVersion }` on the existing StatementRevisionIssuedEvent without changing its constructor/type identity. Legacy stored JSON defaults null and renders “balances unavailable”; no guessed zero, read-time ledger fill or database-querying upcaster. Artifact/read projection copy selected revision snapshots, preserving older revisions.
- Opening = negative deposit-liability ledger sum with BusinessDate before PeriodStart; closing = opening + inclusive period signed movements. Capture one Finance journal watermark W for every component; validate actual opening provenance, dates, currency, trial-balance readiness and direct ledger reconciliation. Tenant-wide trial balance is not an account/date opening source. Finance interest/fee postings count as recorded; no second capitalization/Accounts available-balance claim.
- Existing initial issuance replay stays a no-op. Explicit reissue recomputes both balances/lines at fresh W, appends a revision with replacement/reason and preserves prior/legacy snapshots; existing reissue retries are not idempotent, so no new BFF correction control. Slice 5 owns writer/event/projection/API implementation and actual old-JSON/mixed-stream rebuild/arithmetic/reissue tests.
- Replaced approval questions with accepted ops-as-Finance, 9,999 references, required balances, real October resumable Development seed decisions. Slice 1 is now explicit contract/policy scaffolding: owner-local HTTP DTOs, unused new named policies, Products metadata integration DTO, pre-change JSON compatibility fixtures and focused tests. No endpoint routes, existing policy remapping, publishers, persistence/balance event edits, BFF/Aspire or UI work in slice 1.
