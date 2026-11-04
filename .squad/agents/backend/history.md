# Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.

## Core Context

Agent Backend initialized as Wolverine/Marten Developer.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings


📌 Team update (2026-10-19T13:18:28-04:00): Three example-domain proposals now exist at `docs/proposals/`; the multi-tenant food-delivery proposal is recommended as the first implementation candidate.


Reference sample for CritterWatch/RabbitMQ/Marten/Aspire wiring: https://github.com/JasperFx/CritterStackSamples/tree/main/critterwatch/Fleet.RabbitMq; Wolverine LLM docs: https://wolverinefx.net/llms-full.txt

Core banking implementation plan at docs/plans/05-core-banking-implementation-plan.md — see your owned tasks.

Keycloak realm-per-tenant identity added to core banking (E11) — see docs/plans/05-core-banking-implementation-plan.md.

## 2026-10-19 — E0 synthetic account-to-journal slice
Implemented tenant-bound authorized account opening and reads, transactional Accounts outbox publication, Finance journal posting, allowlisted audit metadata, and replay deduplication. Preserved service boundaries and verified no bearer-token propagation. Final related Aspire validations passed 18/18 initially and 26/26 after the endpoint-per-file work; builds had zero warnings/errors. Evidence: `docs/validation/e0-backend-slice.md`.

### Cold-start schema regression fixed (2026-10-19)
Explicit event-type registration plus `ApplyAllDatabaseChangesOnStartup` fixed cold-start Finance schema initialization across mapped tenants; strict broker polling remained intact. Three consecutive cold suites passed 18/18; no containers/processes remained.

### 2026-10-19 — Endpoint-per-file directive implemented
Moved Accounts/Finance HTTP features to one-file handlers with colocated contracts/validation, preserving routes and behavior. Added strict validation/no-write coverage. Full solution build was clean and Aspire suite passed 26/26; no AppHost changes.

### 2026-10-19 — E1 two-bank tenancy complete
Added HarborCU realm/database, issuer-derived tenant routing, per-tenant schema initialization, and pre-inbox master-store quarantine for invalid broker traffic; retained valid durable tenant delivery. Two consecutive cold suites passed 48/48, including cross-bank isolation and schema reapplication checks. Evidence: `docs/validation/e0-backend-slice.md`.

### 2026-10-19 — E7-S2 durable transactions, retries and idempotency
Added tenant-scoped hashed idempotency with original-response replay/conflict behavior, durable inbox/outbox, bounded transient retries, PostgreSQL dead-letter storage, and exact-envelope replay. Two consecutive cold suites passed 55/55; build had zero warnings/errors. Evidence: `docs/validation/e7-durability.md`.

### 2026-10-20 — E11-S2/S3 role and service authorization complete
Enforced realm/tenant/role scopes and stored-party ownership; used native AMQP UserId for broker provenance and separated Finance service identity from human audit context. Added validated EOD client-credential flow without forwarding tokens. Full build and contract tests passed; two cold Aspire runs passed 102/102 each. Evidence: `docs/validation/e11-identity.md`. Per-BC contract ownership was accepted and implemented by Architect at 11:20.

### 2026-10-20 — E2 Party onboarding and account eligibility complete
- Published docs/validation/e2-party.md first for Platform/Tester coordination. Added CoreBanking.Party.Api (Wolverine HTTP, Marten database-per-tenant, CritterWatch, development launch profile) plus non-production CoreBanking.DemoFixtures. Party and OnboardingCase streams start atomically; durable local KYC uses [WriteAggregate] OnboardingCase + Events and writes Party decision + outgoing integration event in one transaction. Fixture names SYNTHETIC / documents DEMO-; APPROVE prefix deterministically approves, other valid demo docs reject with reason code.
- Added PartyIneligibleV1 publisher-owned contract and privacy/compatibility/ownership coverage, preserving PartyEligible wire identity. OnboardingStatus async SingleStreamProjection exposes state/reason and IEvent.Version/Sequence. Pinned Wolverine6.51.1/Marten9.50.3 build verified; official Marten docs explicitly confirm daemon handles multiple databases without extra enablement. AddAsyncDaemon(Solo) is this single-instance demo, not production HA.
- Accounts now consumes PartyEligible/Ineligible through accounts.party-eligibility, validating native party-service user_id and tenant/issuer/actor/source before durable tenant inbox. Invalid traffic quarantines to master. Default Accounts control queue cannot bypass this with a forged authenticated_service_id. Party's Rabbit control queue rejects local RegisterParty/RunSyntheticKyc injection before tenant storage; HTTP roles and local queue are the only workflow entry. Provenance focus10/10 includes shared-vhost local-command injection.
- Both account routes require an eligible GUID PartyId, fail400 before writes otherwise; account ownership retains canonical party_id comparison. Platform aligns customer1/2 claims to11111111-1111-1111-1111-111111111111 /22222222-2222-2222-2222-222222222222 and owns Party hosting/broker/DB provisioning. Teller/customer-service register/run; auditor reads only; customer/ops and cross-bank access denied. Registration adds optional hashed tenant-local Idempotency-Key with201 replay/409 mismatch.
- Cold-start learning: new Party service needs matching Development launchSettings profile or HTTP Keycloak metadata correctly fails HTTPS enforcement. Explicit Schema.For<EligibleParty>() eagerly creates new read-model table before direct polling. Marten persisted document JSON is PascalCase even though HTTP JSON is camelCase; direct SQL data::text returns the payload root, not an outer data wrapper. Tester corrected probes/setup, keeping assertions strict.
- FINAL full solution build0warnings/errors; contracts53/53; two consecutive cold full Aspire suites127/127 each, failed/skipped0 (~1m57s /1m56s). Existing shared CoreBanking.Tests Aspire fixture supplies real HTTP/isolation/projection tests, not a second CoreBanking.Party.Tests/Alba harness; plan wording updated honestly. Final containers (including stopped), ports18080/18085 and service/DCP processes empty; diagnostic TRX scratch removed. README onboarding curl/architecture/evidence and E2 checks updated, no commit.

### 2026-10-20 — E3 Products catalog and immutable account terms complete
- Published docs/validation/e3-products.md FIRST to coordinate Platform/Tester. Added Products.Service with endpoint/handler-per-file Features slices, composition-only Program, event-sourced DepositProduct lifecycle, append-only effective-dated versions, typed fee/rate/currency/day-count/rounding terms, version documents, async Marten aggregate-snapshot catalog and Solo daemon. Explicit ISO asOf calendar dates avoid server timezone/DST inference; terminal retirement excluded from catalog (not a historical retirement ledger). Writes use existing ops capability; reads ops/teller/customer-service/auditor. No hidden seeding; README creates demo products by API.
- Publisher-owned ProductVersionPublishedV1 retains constructor/wire identity with additive feeRules(empty)/rounding(ToEven); added ProductRetiredV1 and strict contract ownership/compatibility coverage. Outbox atomically commits with local event/version-document writes. Products broker control queue quarantines injected local commands; AutoProvision is Development-only.
- Accounts consumes through dedicated products-service-native-user_id authenticated queue, validating issuer/tenant/actor/source/source_event_id before tenant inbox, with master quarantine and default-control-queue bypass protection. AvailableProduct uses optimistic concurrency, immutable version entries and terminal retirement tombstones. Both opening routes require productId/asOf plus existing eligible party; optional version must equal latest effective. AccountOpened/DepositAccount/read APIs retain complete terms and business date; future publications cannot change existing accounts. Idempotency digest includes selection.
- Platform owns AppHost/fixtures and verified Products18086, both tenant/master DBs, service Rabbit identity/consumers and health200 before releasing runtime. Backend ran final full suites; Tester adapted shared helpers without weakening assertions. First exploratory154/155 had own draft async projection racing a strict no-write baseline; Tester fixed exact pre-baseline projection waits. Two new consecutive cold full Aspire suites passed155/155 each, failures/skips0 (6m17s/6m18s). Final solution build0warnings/errors; contracts56/56. Podman ps-a, service/dashboard listeners and CoreBanking/DCP processes empty. E3 checkboxes/README/evidence updated; no commit.

### 2026-11-04 — Spec 07 Slice 1 read contracts and policy scaffolding
- Added owner-local typed lookup contracts for Party directory/summary, Products all-status catalog, Accounts party directory/product labels, Finance statement collection/readiness, and Accruals input evidence. DTOs carry bounded paging/filter definitions, same-owner freshness, and nullable legacy/pending values without adding routes, persistence, projections, or cross-context read assemblies.
- Added unused `StaffDirectoryRead`, `AccountDirectoryRead`, and `FinanceRead` policies with same-bank validation in ServiceDefaults and matching BFF policy definitions. Existing role lists, realm fixtures, and active route policy mappings remain unchanged.
- Added publisher-owned `ProductDisplayMetadataPublishedV1` with nullable labels and stable wire alias; added tests preserving existing `ProductVersionPublishedV1` behavior. Added representative PascalCase stored JSON fixtures for pre-change `ProductDrafted`, local Accounts `AccountOpened` (distinct from the integration contract), and Finance `StatementRevisionIssuedEvent` without `Balances`; no persisted event or statement writer/projection was changed.
- Validation: default `dotnet build CoreBanking.slnx --no-restore --verbosity quiet -clp:ErrorsOnly` succeeded (0 errors; 20 repository/package-source warnings). Contract tests 67/67; focused `ContractScaffoldingTests` 14/14; focused `PortalAuthorizationPolicyTests` 12/12; fast isolated CI filter 143/143. No Aspire/live stack or commit.
### Scope clarification — 2026-11-04
Final scope review applied the explicit no-BFF-change exclusion: no BFF source, forwarding, or UI changes are retained. The optional Portal policy helper and its temporary focused test were removed; only the unused ServiceDefaults policies and their service policy matrix remain. The Portal policy test run (12/12) was exploratory and is not part of the final deliverable.
### 2026-11-04 — Spec 07 Slice 2 Party directory and backfill
- Implemented Party-owned transactional `PartyDirectoryEntry` documents (not an event projection), initialized atomically during registration and maintained alongside profile replacement and `PartyScreened`. Directory/profile writes use optimistic concurrency; profile replacement and reconciliation reload/retry on conflicts, while Wolverine retries KYC document conflicts. Idempotent registration and KYC replays do not overwrite or duplicate current state.
- Added paged directory search and known-Party summary endpoints under `StaffDirectoryRead`. Search normalizes Unicode compatibility forms, strips diacritics, folds case, collapses whitespace, and uses literal server-side substring matching across display/legal/trading/synthetic names. Eligibility is filtered before count/page; DTOs expose only display name, masked reference, first profile-address locality, and eligibility metadata.
- Added B-tree indexes for normalized display/legal/trading/synthetic names and eligibility. Startup reconciliation scans tenant-local `onboarding_started` events and rebuilds missing/stale entries from current profiles plus current Party stream state, preserving mutable profiles.
- Validation: solution build succeeded (0 errors, 23 warnings); new Party directory tests 3/3; Party-related existing tests 80/80; Contracts tests 67/67; CI fast isolated group 143/143. No commit and no full Aspire suite run.

## 2026-11-04 — Spec 07 slice 3: Products metadata/catalog
- Added new assignment events and immutable tenant-local code reservation inserts, required new-draft type/code, canonical request digest with legacy receipt replay, nullable known-ID/as-of metadata, SQL-backed all-status paging/search, and local async progress evidence (progress read before rows).
- Ops can perform explicit bounded mapping backfill or replay metadata; no inferred/automatic legacy classification. Retired reservations are permanent and missing reservation repair is idempotent. Existing product snapshot is extended/rebuildable; no new projection topology.
- New ProductDisplayMetadataPublishedV1 uses existing products.events/accounts.product-catalog durable route and native products-service identity, matching economic actor/issuer/tenant/source provenance. Emission remains gated OFF until slice 4 Accounts consumer deployment; replay endpoint refuses while disabled. No Accounts/BFF/UI changes.
- Deterministic PostgreSQL races verify reservation insert-init retries, same-key/changed-request draft races, simultaneous backfill/assignment/publication, and conservative progress ordering. Keyed draft stream collisions can precede receipt inserts: added ExistingStreamIdCollisionException retries so fresh attempts resolve committed receipts. Duplicate/older/conflicting revision fold and actual outbox rollback/publication are covered.
- Validation final: solution build succeeds; new focused 51/51; existing Products + scaffolding 30/30; contracts 67/67; existing fast group 143/143; diff check clean. Focused fixture owns isolated PostgreSQL/Docker-or-Podman resources and production Products Alba host with external transports stubbed. No live Aspire/Keycloak/RabbitMQ run and no commit. Owned containers cleaned.
- Decision: decisions/inbox/backend-slice3-products.md. Documentation: docs/validation/e3-products.md includes operator mapping/replay, null/revision-0 semantics, deployment rebuild and gate instructions. Pre-existing Platform/memory changes preserved.


### 2026-11-04 — Spec 07 slice 4: Accounts references and directory
Implemented Accounts-owned four-digit tenant-local display references (masked as `••1234`), a never-reused 9,999-reference ceiling, transactional account reservation and directory projection, Accounts-by-Party paging, operations repair/backfill, and local product/version display metadata consumption. Reference reservations are rebuilt/reconciled from events; assignments are non-economic and account openings retain stable references across replay/restore. New directory entries preserve legacy missing links and report product labels as Pending until valid local metadata arrives. The product metadata consumer validates publisher provenance/tenant context and accepts only newer revisions, idempotent exact duplicates, and rejects same-revision conflicts. Products metadata emission remains disabled by default outside the explicitly wired AppHost; the existing Products replay path supports historical backfill after Accounts is deployed. RabbitMQ existing exchange/queue routing is consumed with the Accounts broker identity/provenance checks; no economic contracts or balances changed.

A deterministic same-idempotency-key race initially exposed the HTTP stream collision path bypassing Wolverine messaging retry policies. The account opening flow now acquires the tenant allocator stream's exclusive write lock and rechecks the idempotency receipt before allocating/starting a stream; both racing callers return the same account and reference without a duplicate stream or reservation. Retry policies remain for fresh-session retryable storage conflicts.

Validation: full `CoreBanking.slnx` build succeeded (0 errors, 19 existing warnings); slice 4 + Product slice 3/metadata tests 57/57; non-Aspire Accounts regressions 23/23; CI fast selector 143/143; contracts 67/67; `git diff --check` clean. Counts overlap. No live Aspire run and no commit. BFF/UI/Finance were not changed. Pre-existing Platform history and memory changes were preserved.