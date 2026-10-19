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


### 2026-10-19 — E0 Aspire test baseline
- Added `tests/CoreBanking.Tests` as a .NET 10/xUnit 2 Aspire.Hosting.Testing project. Central package pins validated by restore/build.
- Use `DistributedApplicationTestingBuilder` once per serialized collection; `GetConnectionStringAsync` returns `ValueTask<string?>` in Aspire.Hosting.Testing 13.6.1.
- Runtime realm loading keeps local-only fixture credentials out of source; query tenant `mt_events` via Npgsql using the app model's resolved DB connection to assert event actor metadata and journal event count/balance.
- Aspire full-stack tests must not run while another agent owns AppHost live validation. Build validation can run independently, but leave AppHost start/stop to the owner until handoff.
### 2026-10-19 — Final E0 validation (supersedes initial baseline status)
- Upgraded successfully to requested xUnit **v3 3.2.2** on .NET 10; `IAsyncLifetime` uses `ValueTask`. VSTest adapter 3.1.5 works. Full suite now **18 passed / 0 skipped / 0 failed**, about 20 seconds; full solution build **0 warnings / 0 errors**.
- Aspire.Hosting.Testing defaults `DcpPublisher:RandomizePorts=true`. With this AppHost's deliberate fixed Keycloak hostname/Authority, token acquisition works but API validation returns 401 unless the fixture passes `DcpPublisher:RandomizePorts=false`. Keep the suite serialized and do not overlap manual AppHost runs.
- Verified final event actor/subject/tenant/issuer/causation metadata and matching Accounts→Finance correlation with real databases; token bytes are absent. Finance pure tests reject imbalance and envelope identity/tenant mismatches.
- Backend released AppHost before test execution. Fixture cleanup verified with empty Podman container listing; scratch build/test logs removed. No license configured; CritterWatch HTTP shell returned 200. No source service files changed, no commits.
- E9 Aspire package/setup and license-free startup tasks checked. Alba, replay automation, second-tenant isolation, browser login, and expanded negative JWT coverage intentionally remain open; rationale/run command are in the test README.
### 2026-10-19 — Cold-start schema race follow-up
- Coordinator observed a fresh-start Finance `42P01` (`mt_events` missing) after the initial passing suite. Backend fixed both Marten registrations by explicitly registering their internal event type and applying all mapped tenant database changes on startup before Wolverine integration.
- Backend reports three consecutive fresh full-suite runs, each **18 passed / 0 skipped / 0 failed** (~19 seconds), build **0 warnings / 0 errors**, and no containers remaining between runs. Tester did not launch competing AppHosts.
- Kept the Finance polling assertion strict: no missing-schema exception suppression was added, so schema-startup regressions remain visible.
### 2026-10-19 — Endpoint feature refactor validation handoff
- Backend reports endpoint-per-file refactor completed with existing strict integration assertions unchanged; added eight authenticated invalid-open-account cases covering negative/fractional-cent amounts and malformed/null/unsupported currencies. Assertions require HTTP 400 ValidationProblemDetails, field errors, and unchanged event counts.
- Backend-reported full validation: **26 passed / 0 skipped / 0 failed** (~20 seconds), build **0 warnings / 0 errors**. All containers and service/DCP processes stopped and scratch files removed. Tester did not launch overlapping validation.
- Accounts endpoint types now live in `Features/OpenAccount.cs`, `Features/GetAccount.cs`, and `Features/Ping.cs`; Finance diagnostics lives in `Features/GetJournalDiagnostics.cs`. Success routes/JSON are unchanged.
Convention: one Wolverine endpoint/handler per file with its request/response contracts and validators (Features/ folder); shared integration events stay in CoreBanking.Contracts.

### 2026-10-19 — E1 isolation test implementation and Backend validation handoff
- Added ten full-stack cases in `TenantIsolationTests`: each bank owns account/read/journal state only in its own DBs, foreign token reads cannot leak it, own scoped reads work, signed mismatched/unknown tenant claims and foreign/unknown scoped routes deny without writes, per-realm issuer/token alignment, and four distinct initialized databases.
- Added nine fast `TenantProvisioningTests` cases covering canonical tenant different from realm name, unknown/retired issuer and mismatched tenant rejection, missing/swapped/cross-context DB connections, duplicate/partial bank entries and absent service client.
- `DemoIdentity.Load(realm)` and optional token `clientId` load Backend-owned realm credentials; project copies all realm exports. Backend fixture contract: harborcu teller2; demobank core-banking-mismatched and core-banking-unknown clients for genuinely signed invalid-context tokens.
- Full solution compilation after test additions: zero warnings/errors. No tests/AppHost launched: Backend owns final full Aspire run and cleanup; expected suite total45. E9 add-two-tenant-fullstack checkbox ticked; broader E1 tests task remains pending repeated schema setup evidence.
- Test README and tester-e1-isolation decision record document coverage boundaries. No service/realm source changes and no commits.
### 2026-10-19 — E1 broker regressions exposed an unknown-tenant ingress failure
- Backend reports two initial cold E1 suites passed45/45 before adding the two broker cases.
- New strict broker tests revealed that an unknown native envelope tenant does not reach durable poison storage within30 seconds and stalls the Finance listener, preventing subsequent valid messages from journaling. Backend is investigating tenant-aware durable inbox routing before handler dispatch; handler exception policy alone did not repair it.
- Tests retain precise message-id poison observation and all-four-DB no-write assertions. No competing runtime started. Do not claim E1-S2 broker failure handling complete until Backend fixes the source and runs the expanded47-case suite.
### 2026-10-19 — E1 final validation
- Backend reports two final fresh Podman runs, each **47 passed / 0 skipped / 0 failed** (~22 seconds), build **0 warnings / 0 errors**. Both strict Rabbit poison cases passed unchanged after ingress quarantine fix.
- Backend confirmed all validation containers/processes cleaned up and runtime released. Tester did not start overlapping runtime and made only final documentation edits after successful runs.
- Final E1 test delta: 10 HTTP/DB isolation cases,9 provisioning cases,2 broker cases (21 additions to baseline26). Both bank realm credentials/negative clients verified from Backend-owned fixtures without printing values.
- E9 fullstack isolation task checked. Backend owns remaining E1/E11 plan/documentation updates. No commits. Test README now distinguishes passing E1 coverage from future browser callbacks, persistent migration reapplication and tracked-session replay.
### 2026-10-19 — E1 live-schema reapplication gate closed
- At Backend request added `TenantSchemaReapplicationTests` using shared production Accounts/Finance Configure helpers, not duplicated test mappings. Seeds real account+journal per bank, snapshots complete mt_events/mt_streams rows and mt_* column/index definitions, reapplies all mapped business schemas twice in each context, and compares after each pass.
- Backend reports first final **48/48 passed**, no skips/failures (~23 seconds), build zero warnings/errors. This validates repeat schema application against the same existing live four tenant DBs, beyond fresh disposable provisioning.
- E1-S1 unknown/wrong/repeatable-schema test task now checked. Second final48 run is in progress under Backend ownership; Tester did not launch runtime.
- Final confirmation: Backend reports second final48-case cold suite passed **48/48** (~22 seconds); both final runs48/48 (23s,22s), no skips/failures, build zero warnings/errors. Backend verified empty container and CoreBanking/DCP process checks. Test README finalized; no additional executable edits or commits.
## 2026-10-19 — E7-S2 durability tests (written and compiled; live run delegated to Backend)

- Added seven serialized Aspire tests in HttpIdempotencyTests, BrokerDurabilityTests and AuditPropagationTests plus test-only DurabilityProbe/FinanceStorageFailure helpers. Existing tests unchanged.
- HTTP: same-key/same-body original 201/body/id, one Accounts stream/event and Finance journal; changed body 409/no business writes; independent key/replay across demobank and harborcu.
- Broker: committed Accounts outbox capture, stable AccountId/source_event_id replay under fresh message IDs; exact durable inbox Handled acknowledgement before full Finance event-row no-op comparison.
- Retry: stream-scoped mt_events PostgreSQL trigger raises SQLSTATE 40001; nontransactional sequence proves attempts. Two failures then third success. Exhaustion must enter exact-id Wolverine dead-letter storage with no partial events/streams; repair and documented replayable SQL flag recover original envelope, then another source-event duplicate stays a no-op. SQL objects/capture queues clean up through async disposal.
- Audit: validated username/allowlisted actor, subject, issuer, tenant, publisher, source-event key and correlation/causation reach Finance. Spoofed HTTP headers must be ignored. Scan wire/event/all six databases' durable envelope rows, decoding bytea bodies; reject bearer/Authorization/token/role data without printing credentials.
- Aligned with Backend-owned docs/validation/e7-durability.md; recorded early assumptions and ready/new test names in decision inbox. Updated test README and E7 test-only plan checkboxes with explicit live-validation-pending caveat.
- `dotnet build tests/CoreBanking.Tests --nologo -v minimal` succeeded twice, 0 warnings/errors. Did not run tests/AppHost (Backend owns live container execution). No commits.

### E7 live-validation follow-up
Backend's first live run: 53 pass, retry/error cases exposed Marten wrapping PostgreSQL serialization failures as JasperFx.ConcurrencyException. Updated only dead-letter inspection to assert exact envelope id, exact typeof(JasperFx.ConcurrencyException).FullName and exact `Write collision detected while committing the transaction` message. Sequence attempt counts, no-write-before-replay and exactly-one-journal assertions remain unchanged. Backend adds bounded ConcurrencyException retry policy. Rebuild passed 0 warnings/errors; no tests/AppHost run by Tester.

### E7 exact observed exception correction
Backend rerun of strict transient test with added safe timeout diagnostics observed sequence=1, no inbox row, finance-demobank.wolverine_dead_letters holding exact message id with replayable=false. Actual pinned Marten wrapper is Marten.Exceptions.ConcurrentUpdateException, exact message `Write collision detected while commiting the transaction.` (upstream spelling/punctuation). Corrected only exact expected type/message accordingly; previous JasperFx assumption was disproven. Backend switches bounded retry policy to actual wrapper. All strict attempt/no-write/replay/idempotency assertions preserved. Rebuild 0 warnings/errors, no live execution by Tester.
