# Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.

## Core Context

Agent Tester initialized as QA Engineer.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings


📌 Team update (2026-10-19T13:18:28-04:00): Three example-domain proposals now exist at `docs/proposals/`; the multi-tenant food-delivery proposal is recommended as the first implementation candidate.


Core banking implementation plan at docs/plans/05-core-banking-implementation-plan.md — see your owned tasks.

Keycloak realm-per-tenant identity added to core banking (E11) — see docs/plans/05-core-banking-implementation-plan.md.


### 2026-10-20 — E11 identity/access/service provenance tests
- Added 45 cases across IdentityTokenTests (10), AccessPolicyTests (12), ServiceProvenanceTests (21), ScheduledServiceIdentityTests (2), all in tests/CoreBanking.Tests. Both realms cover real signed wrong-audience/short-expiry, locally untrusted unknown issuer, claim/route mismatch, all five role policies, ownership and cross-bank denial.
- Added IdentityProbe full business/outbox snapshots and exact-ID poison polling, and BrokerPublisher actual AMQP publishing from Aspire-resolved accounts-service/finance-service credentials with native UserId, confirms and mandatory routing. Native UserId impersonation must close broker channel with 406; arbitrary audit identity headers cannot grant provenance. Rabbit users are multi-bank service principals, not per-bank ACLs.
- Updated old E1/E7 publish helpers to authenticate trusted producer, and old protected Finance diagnostics probes to acquire ops tokens; existing assertions remain strict.
- EOD tests use Finance POST/GET and persist Finance-only stream under jobId; validate finance-jobs service actor separately from ops initiating username/subject/issuer, tenant/correlation/causation and no JWT in event audit. No durable service bearer tokens; initial service_token contract was replaced by native broker provenance after coordination.
- Updated tests README with E11 written-only checkboxes. Latest tester-only build with -p:BuildProjectReferences=false --no-restore: 0 warnings/errors; ordinary builds passed before parallel source edits, final ordinary build pending Backend's in-progress authentication imports. Never ran AppHost/suite, never committed or edited src/realms/docs. Ready inbox lists all methods and current build caveat. Backend owns live verification.

### 2026-10-20 — E11 live-validation fixture follow-up
Backend's first cold suite reported 94/100. At Backend request, aligned FinanceInvariantTests valid envelope with new handler requirements actor_kind=human and authenticated_service_id=accounts-service; removed obsolete actor_role from fixture. Kept every existing mutation denial and added two direct denial cases for actor_kind/authenticated_service_id mutations (expected total suite 102). Diff whitespace check clean; no Tester build/runtime execution during Backend validation. Remaining live failures source/fixture investigation remains Backend-owned.

### 2026-10-20 — E11 final Backend validation
Backend reports final cold full suites 102/102 twice, zero failed/skipped, contract tests 5/5, full build zero warnings/errors. Includes FinanceInvariant trusted actor/service fixture update plus two mutation regressions, and safe EOD diagnostics limited to exception type/stack frames and redacted service-location message. Tester never ran AppHost/tests; Backend owned all runtime verification and confirmed empty Podman resources, ports free and lock removed. Final evidence appended to tester-e11-ready inbox.

### 2026-10-19 — E0 Aspire test baseline

**Condensed history summary:** Established a serialized Aspire.Hosting.Testing fixture on fixed Keycloak/Accounts ports; kept full-stack tests isolated from concurrent AppHost owners. Documented database event/audit assertions and deferred replay, second-tenant, browser, and broader negative-token coverage.

### 2026-10-19 — Final E0 validation (supersedes initial baseline status)

**Condensed history summary:** Upgraded to xUnit v3 and passed 18/18 with no skips plus a zero-warning/error solution build. Verified issuer, actor, tenant, correlation/causation and balanced Finance journal metadata; cleanup left no containers. Fixed-port tests require DcpPublisher:RandomizePorts=false.

### 2026-10-19 — Cold-start schema race follow-up

**Condensed history summary:** Finance cold-start exposed missing mt_events schema. Backend registered event types and applies all mapped tenant schemas before startup; three fresh suites passed 18/18. Kept strict polling so schema failures remain visible.

### 2026-10-19 — Endpoint feature refactor validation handoff

**Condensed history summary:** Validated one endpoint/handler per file with unchanged success behavior and strict invalid-account validation. Backend reported 26/26 and a clean build; eight new cases require HTTP 400 field errors and unchanged event counts. No competing runtime was started.

### 2026-10-19 — E1 isolation test implementation and Backend validation handoff

**Condensed history summary:** Added two-bank isolation and provisioning coverage: ten full-stack cases plus nine fast registry cases for issuer/tenant and database mapping failures. Compiled cleanly; Backend retained live-suite ownership and the final run later verified isolation.

### 2026-10-19 — E1 broker regressions exposed an unknown-tenant ingress failure

**Condensed history summary:** Strict broker tests exposed that an unknown native tenant could fail before durable poison routing and stall Finance. Preserved exact-ID/no-write assertions; Backend owned the ingress quarantine fix and rerun.

### 2026-10-19 — E1 final validation

**Condensed history summary:** Backend reported two cold 47/47 suites after ingress quarantine, zero build warnings/errors, and clean runtime shutdown. Strict poison cases remained unchanged; Tester did not run the AppHost.

### 2026-10-19 — E1 live-schema reapplication gate closed

**Condensed history summary:** Added shared-production-helper tests that snapshot all four business databases and reapply schemas twice without changing events, streams, columns, or indexes. Backend reported two 48/48 runs and clean shutdown.

## 2026-10-19 — E7-S2 durability tests (written and compiled; live run delegated to Backend)

**Condensed history summary:** Added seven serialized durability/audit scenarios for idempotency, duplicate delivery, retry/dead-letter replay, and credential-free audit propagation. Tester builds passed with zero warnings/errors; Backend owned all live execution and cleanup.

### E7 live-validation follow-up

**Condensed history summary:** Backend's first live durability run exposed Marten wrapping PostgreSQL serialization failures; strict dead-letter assertions were updated to the observed runtime exception while preserving attempt, no-partial-write, replay, and one-journal checks.

### E7 exact observed exception correction

**Condensed history summary:** Timeout evidence identified the pinned exception as Marten.Exceptions.ConcurrentUpdateException with its exact upstream message. Updated only the expected type/message; compile passed and Backend retained live-run ownership.


📌 Team update (2026-10-20T11:20:00-04:00): Per-BC message contracts now live in CoreBanking.Party.Contracts, CoreBanking.Products.Contracts, CoreBanking.Accounts.Contracts, CoreBanking.Accruals.Contracts, and CoreBanking.Finance.Contracts; the message-free shared kernel is CoreBanking.Contracts.Abstractions. Events are owned by publishers, commands by consumers; wire aliases are preserved. — decided by Brad Jolicoeur, implemented by Architect.

### 2026-10-20 — E2-S2 Party onboarding and eligible-account tests
- Added Party end-to-end coverage for deterministic approved/rejected decisions in both tenants, reason codes, projection state/version/global position, integration message identity and evidence-free payload, full register/read/KYC role matrix, auditor read-only, tenant/cross-bank isolation, and account rejection for missing/unknown/ineligible/foreign-bank parties followed by eligible account success. Added optional Party registration idempotency replay/conflict/invalid-key cases and Party broker provenance quarantines for publisher/user/forged headers, tenant/issuer/actor/bearer variants on both Accounts eligibility and default queues.
- Updated existing account-opening tests and shared durability/identity helpers to onboard synthetic approved parties and poll Accounts eligibility read models before account operations. Added Party API client/readiness to the serialized Aspire fixture. Documented choice not to create a separate Party/Alba test project because the tests exercise live Keycloak, Marten async daemon, Rabbit and Accounts integration; no duplicate host or seams needed.
- Final test-project build passed with 0 warnings/errors. Pure Party realm/BankTenantRegistry/TenantProvisioning tests passed 14/14. Fixed Backend-identified Marten casing issue by matching `IsEligible` case-insensitively. Tester did not run AppHost or Aspire suite; Backend owns targeted/full runtime verification.


### 2026-10-20 — Party Rabbit control-queue command-injection test
- In response to Backend's hardening of Party Rabbit ingress, added `PartyBrokerProvenanceTests.BrokerCannotInjectLocalRegisterPartyCommandIntoPartyControlQueue`. It uses the live broker, authenticates as `accounts-service`, sends a serialized local RegisterParty identity to the `party` control queue, requires the exact message ID in Party master dead-letter storage, and asserts no target party stream/events plus unchanged business snapshots. Also updated the Party test README and ready handoff. Backend owns compiling the last amendment into its next cold full run because its live validation is currently in progress; prior compilation was clean (0 warnings/errors) and 14 pure tests passed.

### 2026-10-20 — E2 full-suite account fixtures follow-up
Backend's first E2 run found five remaining raw account-open setup requests in TenantIsolationTests, BrokerTenantIsolationTests, and TenantSchemaReapplicationTests, plus PascalCase `PartyId` in the Marten AccountOpened data checked by PartyOnboardingTests. Adapted those three setup paths to explicitly onboard and await Accounts eligibility before opening; BrokerTenantIsolationTests reuses the shared IdentityProbe open helper. Changed the event field assertion to case-insensitive lookup without relaxing the exact expected party id. These revisions are source-complete; Backend owns rebuild and two cold full suites after concurrent runtime coordination. No full suite run by Tester.- 2026-10-20: E2 final fix — account-event `partyId` asserted on `data::text` root (no wrapper); build 0/0. Recorded agreement: E2-S2 uses existing Aspire HTTP suite, not Alba/CoreBanking.Party.Tests.
- 2026-10-20: E2 verified by Backend — two cold full suites 127/127 (0 failed/skipped), provenance focus 10/10, contracts 53/53, build 0/0. Runtime cleaned up. No commits.


### 2026-10-20: E3 Product Catalog test coverage
Added E3 integration tests for product lifecycle/immutability, term validation, effective-date and tenant catalog filtering, role matrix, product-bound account opening snapshots, later-version behavior, rejected product choices with strict no-write snapshots, and Products broker provenance/local-command injection. Added `ProductProbe` to create/publish test-owned products, wait for async Products/Accounts projections, and share explicit product selection in account-opening helpers. Updated related test README. `dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --nologo -v minimal` passed with 0 warnings/errors. Did not run AppHost/Aspire suite; Platform/Backend own runtime validation.

E3 first live validation feedback: invalid-terms baseline raced its own draft's async Product snapshot. Added deterministic projection waits after draft/define/publish/retire setup commands in ProductProbe, leaving strict before/after business+outbox snapshots untouched. Test project builds with 0 warnings/errors; Backend owns rerun.

E3 final validation reported by Backend (2026-10-20): two consecutive cold full Aspire runs passed 155/155 each, zero failures/skips; final solution build 0 warnings/errors; contracts 56/56. Podman containers, service/dashboard listeners, and CoreBanking/DCP processes absent after cleanup. Tester made no edits during consecutive runs and did not execute runtime. Backend finalized E3 plan and validation documentation; no commit.

### 2026-11-04: Spec 07 slice 2 insert-conflict retry revision
- Revision author after Backend/Platform lockout: added Wolverine plain and nested `JasperFx.DocumentAlreadyExistsException` policies in Party Program with 50/200/500 ms cooldowns. KYC retries through generated transactional middleware with a fresh Marten session.
- Verified profile PUT and hosted directory backfill already catch document-insert conflicts plus concurrency/aggregate failures in bounded fresh-session loops; no changes needed there.
- Replaced KYC test-side exception expectation/manual re-invocation with scoped production `IMessageBus.InvokeAsync`. A test-only Marten save listener deterministically commits the competing profile after KYC reads; the successful invocation asserts exactly two distinct sessions, final Eligible directory with updated profile, and replay leaves exactly one PartyScreened and one SyntheticKycCompleted event.
- Mutation evidence: removing only new document-insert policies made missing-directory KYC fail (DocumentAlreadyExistsException), existing-directory passed (1 failed/1 passed); restored production policies before final validation.
- Debug solution build passed (0 errors; existing warnings). Final fixture-driven tests: directory 9/9 incl concurrency 6/6, Party-related 91/91, contracts 67/67, exact CI fast selector 143/143; zero final failures/skips. No separate live Aspire/demo run and no commit. Logs/TRX retained under artifacts/tester-retry-* and TestResults/tester-retry-*.


### 2026-11-04: Accounts slice 4 reconciliation reviewer revisions
- Reconciliation now repairs missing or incomplete directory entries from the current `DepositAccount` aggregate under `FetchForExclusiveWriting`, including Party, product/version, currency, reference and lifecycle status. It skips unchanged rows, so repeated reconciliation does not rewrite correct entries; directory materialization continues even when reference issuance reaches the ceiling.
- Empty allocator initialization retries stream-collision and concurrency failures in fresh sessions before startup reconciliation completes. Added deterministic regressions: both concurrent initializers are held until they have observed the absent allocator; historical accounts are seeded without directory entries; a lifecycle change is committed during backfill and must remain in the final row.
- Validation: solution build succeeded (0 errors, 19 warnings); slice 4 + Product slice 3/metadata 59/59; non-Aspire Accounts regressions 23/23; contracts 67/67; exact CI fast selector 143/143. No commit and no standalone Aspire/demo run; focused fixture-driven tests were run as requested.
