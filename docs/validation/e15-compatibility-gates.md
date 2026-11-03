# E15: Package/API and acceptance-gate reconciliation

**Date:** 2026-11-03

**Scope:** reconcile the implementation plan's package/API verification markers and
open questions against the current pins, source, tests, and recorded runtime evidence.
This is documentation-only; no packages, application behavior, test results, or
historical E12/E13/E14 records were changed.

## Result

The package/API baseline is resolved for the exercised local sample. The verified
baseline is Wolverine 6.56.0, Marten 9.57.0, and CritterWatch 1.1.1, with Aspire
13.6.1 and the pinned Keycloak preview packages. Wolverine 6.56.0 is the coherent
version set actually restored and exercised with CritterWatch 1.1.1; it is not a
claim that Wolverine 6.61.0 or a later line is incompatible or prohibited. A newer
line has not been separately validated.

E13 recorded a Release solution build with zero errors, 64/64 contract tests,
124/124 fast-selector tests, a focused 33/33 selector, the recurring-schedule
recovery regression, and 369/369 `CoreBanking.Tests`. E14 separately recorded a
successful `dotnet build` (default configuration; the recorded command did not
specify Release) and the exact 14/14 targeted Development-fault/accrual tests.
These results validate only the exercised package set and named scenarios; they
do not close behavior gates merely by suite size.

The plan's original aggregate remains **28 explicit checks: 26 supported, 2
exhaustive identity-matrix checks open**. The account-concurrency race is a
separately identified behavior gap/recommendation and is not added to that
denominator.

## Resolved package and API pins

| Gate | Current evidence and disposition |
|---|---|
| SDK and Wolverine/Marten APIs | `global.json` pins .NET SDK 10.0.401 (`latestFeature` roll-forward). `Directory.Packages.props` aligns the direct WolverineFx packages at 6.56.0 and pins Marten 9.57.0. E13 records the restored runtime graph, build, and test results. The source exercises the selected Wolverine HTTP, RabbitMQ, Marten, timestamp replay, transaction, tenant-mapping, and async-daemon APIs. This is a verified baseline, not a cross-version matrix. |
| CritterWatch service and console | The current pins are `Wolverine.CritterWatch` 1.1.1 and `CritterWatch` 1.1.1. E13 checked the published nuspec/runtime graph: WolverineFx 6.56.0 and Marten 9.57.0 are shared by the console and monitored service graphs. JasperFx/Weasel transitive versions differ only in contract-only projects that do not reference Marten; E13 records that distinction and no downgrade warning. The keyless local read-only console smoke is in E0/E13. Licensed actions were not used. |
| Aspire hosting and test APIs | AppHost pins Aspire 13.6.1. Its source uses `AddPostgres`, `AddDatabase`, `AddRabbitMQ`, `WithReference`, `WaitFor`, explicit HTTP endpoints, and the SDK-only launch configuration; E12/E13 recorded successful local starts. `Aspire.Hosting.Testing` 13.6.1 is referenced by `CoreBanking.Tests.csproj`, which uses the running AppHost fixture. No Testcontainers package is used. |
| Keycloak integration and image | `Aspire.Hosting.Keycloak` and `Aspire.Keycloak.Authentication` remain `13.6.1-preview.1.26506.6`; the preview status is real and is not upgraded to “stable” by successful execution. AppHost explicitly pins Keycloak image 26.6.4. E0 records import, discovery, token, endpoint, and readiness checks; E11 records both-realm browser PKCE login, discovery/token/Authority/callback issuer equality, and API acceptance. This validates the selected local HTTP topology. Containerized API backchannel routing and a future stable-package migration remain untested. |
| Test stack | Direct pins are Alba 8.5.3, `Aspire.Hosting.Testing` 13.6.1, Microsoft.NET.Test.Sdk 17.14.1, xunit.v3 3.2.2, and xunit.runner.visualstudio 3.1.5. `CoreBanking.Tests.csproj` compiles and runs against this stack. E13 and E14 provide the scoped counts above; no claim is made about GitHub Actions execution. |

The pins and graph are recorded in [`Directory.Packages.props`](../../Directory.Packages.props),
[`global.json`](../../global.json), and [E13](e13-package-upgrade.md). The implementation
plan's package/API umbrella can therefore be closed for this baseline. The supported
package/API check does not imply a guarantee for untested versions or topologies.

## Acceptance questions and evidence

| Question | Supported sample behavior | Boundary / disposition |
|---|---|---|
| Business date, scheduled dispatch time, calendar, and recorded time | `AccrualDemoPolicy` names `America/New_York`, `"17:00 local time"`, and every calendar day with no holiday/business-day adjustment. The daily recurring cron is `0 17 * * *`; it schedules work at 17:00 local and assigns the occurrence's local date as the business date. `AccrualScheduleTests` checks both DST transitions, weekend dispatch, month-end dispatch, and occurrence-derived business dates; the class is included in E13's 369/369 full suite. `AccrualBatchTests` covers Actual/365 and Actual/360 calculations, product-version selection, rounding, and exact-key replay; E14's targeted selector passed 14/14 and included this class. E10 demonstrates a recorded-time balance boundary distinct from the caller-supplied business date. | 17:00 is a recurring dispatch time/label, not an enforced rule that rejects accrual requests before the bank's legal cutoff. National/bank holidays, per-bank timezone/cutoff configuration, legal day-count policy, full cutoff-boundary enforcement, and production late-arrival/reopen rules are not implemented or claimed; these remain outside sample evidence. |
| Recurring and one-shot scheduling | `CoreBanking.Accruals.Service/Program.cs` registers tenant-specific daily and month-end `ScheduleRecurring` definitions in the fixed timezone. E13 notes Wolverine 6.56.0 uses timers for recurrences with gaps under 15 minutes; these production schedules have day-scale gaps. `AccrualScheduleRestartTests` explicitly applies `.UseScheduledMessages()` to its two-minute probe and proves the pending occurrence, envelope/deduplication identifiers, restart recovery, and one effect; the focused schedule regression passed and the test is included in E13's 369/369 suite. `AccrualScheduleTests` covers cron/DST/month-end mapping. | The two-minute override is test-only and does not change production scheduling. No current production `ScheduleAsync` one-shot flow, hold expiry, cancellation, or replace operation is evidenced. Do not infer persistence/cancel semantics from `ScheduleAsync` alone or from the recurring test. If one-shot scheduling becomes a requirement, first choose durable routing/storage and define identity/cancel/replace behavior, then add a targeted restart/cancel test. |
| Available-funds concurrency (separate follow-up gap, not one of the original 28 checks) | `AccountTransactionCommand.Execute` calls Marten `FetchForWriting<DepositAccount>` before evaluating current state and appending a withdrawal/hold event. `AccountTransactionTests` exercises sequential balance/hold decisions, excess-withdrawal rejection, and resulting watermarks; this class is in E13's 369/369 full suite. | No simultaneous competing-withdrawal or hold-versus-withdrawal race test was recorded. Do not claim serialized available-funds decisions under concurrent commands. Recommend a separately scoped Backend/Tester race test, but do not add it to or substitute it for the original aggregate checklist without Brad's approval. |
| RabbitMQ topology, inbox/outbox, and dead letters | Service `Program.cs` files declare named publishers/listeners, durable outboxes/inboxes, and disable native RabbitMQ DLX at transport/listener level; Wolverine error storage is used. E7 and `BrokerDurabilityTests` exercise retry exhaustion, the exact durable error row, explicit replay, and one journal after replay/duplicate delivery. The E13 focused delivery/provenance/broker-isolation/recovery/month-end selector passed 33/33; the full suite passed 369/369. E11 records broker-validated AMQP `user_id` publisher checks. | This establishes the sample's selected topology and database error-queue policy; it does not make native DLX universally unsupported. Broker outage, production queue ACL hardening, quorum/cluster failure, and alternate topologies are not claimed. |
| Async projections and tenant databases | Accounts, Party, Products, and Finance register `AddAsyncDaemon(DaemonMode.Solo)` with async projections where used. E6's focused lag/rebuild selector passed 8/8. E13 observed DemoBank progress at 3 and HarborCU at 2 in direct database reads and CritterWatch health, with four healthy projection rows carrying database identifiers; E13's full suite passed 369/369. | Supported for the configured local database-per-bank sample, including the observed Finance progress. It is not evidence for multi-node production distribution, every projection failure mode, or readiness gating on all possible tenant topologies. |
| CritterWatch package compatibility | E13's selected and resolved graph, package nuspecs, runtime startup, and projection-progress observations verify CritterWatch 1.1.1 with the Wolverine 6.56.0/Marten 9.57.0 baseline. E0/E13 show keyless read-only operation. | Licensed operator actions and unexercised console features remain outside this acceptance. Historical E12/E13 package snapshots retain their original versions and are not rewritten. |
| Keycloak preview, image, and browser issuer alignment | The exact preview packages and Keycloak 26.6.4 image are pinned. E11's live browser sign-in used both realms and confirmed discovery issuer, token `iss`, named JWT Authority, callback exchange, and API `/ping` alignment. E9's `BrowserFacingLoginTests` passed 2/2 (one PKCE login per realm); E13's containing full suite passed 369/369. | Preview remains preview. The current host-process/public-localhost configuration is exercised; an API moved inside a container would need reachable metadata/backchannel configuration and is not verified. No stable-package migration is claimed. |
| Trusted publisher and delegated human identity | E11 uses RabbitMQ-validated AMQP `user_id`, separate service credentials, and pre-inbox producer checks; E7/E9 cover tenant/publisher and forged-header behavior. The E13 focused delivery/provenance/broker-isolation/recovery/month-end selector passed 33/33. Event actor/issuer headers are treated as audit context, not authorization proof. | Authenticated local service publishers are the sample trust boundary. No signed human delegation, token exchange, or human authorization proof is implemented for downstream messages; that stronger design is explicitly not required or claimed. |
| Audit fields and retention | Marten metadata configuration enables username, correlation ID, causation ID, and headers. E0/E10/E11 show selected actor/issuer/tenant/correlation/causation and service/initiator provenance without storing bearer tokens; E7 documents the allowlist. | The sample does not define or test a production retention schedule, privacy/legal basis, access review, or long-term deletion policy. Do not claim those controls; production retention is outside the synthetic local-only scope. |

## Exact disposition of the plan's prior Verify markers

- SDK/Wolverine/Marten pins and selected API calls: **resolved for the tested baseline** above.
- Aspire hosting, Keycloak package/API and image setup: **runtime-verified for the pinned preview/local topology**; future stable packages and containerized API backchannel remain outside the verified boundary.
- CritterWatch service/console dependency compatibility: **resolved by E13**; Wolverine 6.56.0 is the exercised baseline, not a minimum-version rule.
- Alba/Aspire test package IDs, fixture model, and resource-wait behavior: **resolved by the current project references and successful E13/E14 tests**.
- Rabbit queue ownership, durable endpoints, native-DLX choice, and error replay: **resolved for the selected sample configuration**; no claim about universal DLX policy or broker failure/load tests.
- Stronger user-delegation/token-exchange markers: **accepted limitation**, not a hidden implementation task. The actor headers remain context only.
- Identity cross-product: **still unverified**. Keep both original aggregate checklist entries open. E9's accepted example scope is not acceptance of the exhaustive issuer/audience/lifetime/role/route/tenant/provenance matrix and does not close either checklist item.
- Account concurrency race: a **separately identified behavior gap/recommendation**, not an original aggregate check. The implementation and sequential tests are evidence, not a substitute for a race test; obtain approval before adding this as a plan acceptance requirement.

## Recommended next bounded block

If Brad approves a follow-up, Backend/Tester could add and run a focused
competing-withdrawal plus hold/withdrawal race test against one synthetic
account, asserting no invalid final available balance and no duplicate
committed facts, and recording the losing command's expected response. This
recommendation is outside the plan's original 28-check denominator. Do not
broaden it into load testing or a production concurrency guarantee. Keep holiday calendars, one-shot schedule lifecycle, human delegation, audit
retention, and containerized Keycloak as unimplemented/unverified boundaries.
The exhaustive identity matrix is not accepted out of scope: both original
aggregate entries remain explicitly open.

## Evidence sources

- Current pins/API: `Directory.Packages.props`, `global.json`, `src/CoreBanking.AppHost/CoreBanking.AppHost.csproj`, `tests/CoreBanking.Tests/CoreBanking.Tests.csproj`, and service `Program.cs`/`Persistence/MartenConfiguration.cs`.
- Schedule: `tests/CoreBanking.Tests/AccrualScheduleTests.cs`, `AccrualScheduleRestartTests.cs`, and `AccrualScheduleDefinitions.cs`; E13 package-upgrade results.
- Account transactions: `src/CoreBanking.Accounts.Api/Features/AccountTransactionCommand.cs` and `tests/CoreBanking.Tests/AccountTransactionTests.cs`.
- Rabbit durability: [E7 durability](e7-durability.md), `tests/CoreBanking.Tests/BrokerDurabilityTests.cs`, and [E11 identity verification](e11-identity.md#verification).
- Tenant projection evidence: [E6 Finance recovery](e6-finance-recovery.md) and [E13 package upgrade](e13-package-upgrade.md#verification).
- Identity and runtime: [E0 platform smoke](e0-platform-smoke.md), [E11 identity validation](e11-identity.md#verification), [E12 fresh-clone smoke](e12-fresh-clone-smoke.md), [E13 package upgrade](e13-package-upgrade.md), and [E14 visible recovery demo](e14-visible-recovery-demo.md).
- Final targeted run: [E14 test record](e14-targeted-tests.txt), 14 passed, 0 failed, 0 skipped.
