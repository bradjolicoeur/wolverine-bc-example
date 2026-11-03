# E12 fresh-clone smoke

**Validated:** 2026-11-02

**Source commit:** `5e4ecda6cd982868cf1910946314fe1444d7f8d6` (`main`)

**Result:** The README build and AppHost command ran from a clean local clone.
All nine direct readiness probes returned HTTP 200, and the response-gated
first-account flow plus same-key replays passed **22/22 checks**. CritterWatch
was connected but **not all-green**: its Finance service was Critical with one
active alert and one dead letter. The store/projection view also did not match
the current Finance API result. These runtime observations are retained below;
they are not hidden by the passing API checks.

## Clone provenance and prerequisites

The clone was created with `git clone --no-local` from the local repository at
the source commit above. It was a newly created, clean clone with no `bin` or
`obj` directories before building. It was **not** fetched from GitHub: the
source checkout's branch was ahead of its remote-tracking branch, so this
validates the committed local HEAD, not remote availability or a clean
GitHub-origin clone.

The documented README prerequisites were present: macOS ARM64, .NET SDK
`10.0.401`, Podman `6.0.2`, and the already-running `aspire-rosetta` machine.
The host's NuGet package cache and Podman image cache were pre-populated; the
Podman cache already contained PostgreSQL `18.3`, RabbitMQ
`4.3-management`, and Keycloak `26.6.4`. No clean-machine, empty-cache, or
external-network-availability claim is made. No `.env`, custom local
configuration, or CritterWatch license file was copied or read.

Before launch, ports `18080–18087` and `15888` had no listeners; Podman had no
containers or volumes. The documented Podman environment was used with the
normal launch profile:

```sh
export PATH="/opt/podman/bin:$PATH"
export ASPIRE_CONTAINER_RUNTIME=podman
dotnet build CoreBanking.slnx
dotnet run --project src/CoreBanking.AppHost
```

The build succeeded with **68 NU1507 warnings and zero errors**. The warnings
are NuGet package-source-mapping warnings for the configured multiple sources;
they did not prevent restore or build. The AppHost started at
`2026-11-02T16:35:23-05:00` from the clone directory. Its launched PID was
`39575`; the verified AppHost child was PID `39585`. The resource processes'
working directories were under the clone. All initial readiness probes
returned HTTP 200 within **11.4 seconds**.

| Probe | Result |
|---|---:|
| Keycloak discovery — `demobank` | 200 |
| Keycloak discovery — `harborcu` | 200 |
| Accounts `/health` | 200 |
| Finance `/health` | 200 |
| Party `/health` | 200 |
| Products `/health` | 200 |
| Accruals `/health` | 200 |
| CritterWatch root | 200 |
| Aspire dashboard root | 200 |

The dashboard root redirected the browser to its login page. No dashboard
access-token URL was opened or captured; the HTTP 200 probe does not claim an
authenticated Aspire dashboard visual.

## Direct first-account walkthrough

Requests went directly to the documented local service endpoints, using
disposable realm fixtures and in-memory tokens. No credentials, token values,
Authorization headers, or response bodies containing credentials were printed
or persisted. Synthetic run ID: `e12-freshclone-20261102-1633-5e4ecda`;
business date: `2026-10-20`.

| Gate | Observed result |
|---|---|
| Party registration and onboarding | Registration HTTP 201; onboarding HTTP 200, `Eligible` / `SYNTHETIC_APPROVED`, update position 4. |
| Product | Draft HTTP 201; version 1 defined once with USD, 2.5% annual rate, `Actual365`, `ToEven`, zero monthly fee; publication HTTP 200; catalog returned the matching published terms. |
| Account opening | Teller POST HTTP 201; account `c4d30c2f-2329-54e2-8b31-14eafbba433c`. |
| Balance projection | HTTP 200 within three bounded reads; USD/Open, current and available balance `125.50`, held amount `0`, stream version `1`, projection position `1`. |
| Finance journal | HTTP 200; account/journal IDs matched; `synthetic-cash` `+125.50`, `deposit-liability` `-125.50`; net zero. |
| Finance trial balance | Auditor read returned current state at projection position `1`, target position `1`; the same two lines balanced to zero. |
| Same-key replays | Party, product, and account replays returned the same IDs. Product remained at one version; account stream version remained `1`; Finance journal stayed at two balanced lines; trial balance stayed current. |
| Second bank readiness | `harborcu` teller Accounts ping, ops Products catalog, and auditor Finance trial-balance reads all returned HTTP 200 with the expected tenant. |

The completed response-gated sequence made **24 business HTTP requests**, used
six in-memory token exchanges, and passed **22/22 assertions**. The
projection/journal reads used bounded polling; no fixed-delay success was
assumed.

The first probe attempt exposed an assertion mistake in the smoke helper, not an
application failure: it looked for catalog currency at the top level, while the
actual response nests it under `terms`. Ten bounded, read-only catalog reads
did not match that incorrect predicate. The response schema was inspected
without exposing credentials, the predicate was corrected, and the same run
keys were resumed. The already-defined terms were verified rather than
redefined.

## CritterWatch observations and limits

The CritterWatch Services page was connected and showed **four of five
services Healthy; Finance Critical**. The read-only Timeline showed one active
exception-threshold alert. Dead Letters showed one Finance dead letter on
`finance.account-transactions`, type `RejectedBankEnvelope`, exception type
`RejectedBankTenantException`. The quarantined envelope was not opened, replayed,
or discarded, and the cause was not inferred from its metadata. All application
health endpoints remained HTTP 200.

In the Finance/demobank Event Store Explorer, CritterWatch displayed a main
store high-water mark of `1`, two idle projections, no reported projection
activity, and zero projection dead letters. This does not agree with the direct
Finance API, which returned the current trial balance at position `1`. The
store/projection UI mapping remains unresolved; the direct API response and
replay invariants are the evidence for the business result. This smoke does not
claim that CritterWatch is all-green or that the telemetry discrepancy is fixed.

Visual screenshots are retained as session artifacts, not checked-in binary
files:

- `fresh-clone-validation-report.html` and
  `screenshots/01-fresh-clone-validation-report.png` — sanitized validation
  summary; explicitly labeled as a report, not application UI.
- `screenshots/02-critterwatch-services.png` — connected services and the
  observed Finance alert.
- `screenshots/03-critterwatch-finance-projections.png` — selected
  Finance/demobank store and projection status as displayed by CritterWatch.

## Cleanup

After screenshots and walkthrough completion, SIGINT to the verified AppHost
PID stopped the cloned AppHost and its launched service processes. Podman
reported no remaining containers, and ports `18080–18087` and `15888` were
clear. No unrelated process, container, volume, or shared data was stopped,
removed, reset, or purged. The local clone and validation artifacts were kept
for inspection.

## Follow-up diagnostic — 2026-11-03

The retained clone at source commit `5e4ecda` was rebuilt and started under
the documented Podman environment. Before sending application traffic, the
CritterWatch Dead Letters page reported no entries. This confirms that an
empty first-start state does not itself create the earlier Finance rejection.

Targeted tests passed against the retained clone:

| Test | Result |
|---|---:|
| `AccountWalkingSkeletonTests` | 10/10 |
| `GeneralLedgerTests.AccountTransactionsCreateBalancedJournalsOnceAndHoldsDoNotPost` | 1/1 |
| `GeneralLedgerTests.TrialBalanceSeparatesTenantAndCurrencyAndReportsProjectionFreshness` | 1/1 |

The walking-skeleton test uses the documented `POST /api/accounts` route and
verifies a Finance journal with teller metadata. The transaction test verifies
deposit/withdrawal journal persistence, but explicitly republishes captured
messages with the test publisher identity; it is not proof that every original
outbox delivery passes the production ingress mapper. The projection test
verifies that the tenant-scoped Finance API reports the trial-balance projection
current after writes.

Two hand-driven account/deposit probes produced quarantined messages on both
`finance.account-opened` and `finance.account-transactions`; one used the
canonical `/api/accounts` route. CritterWatch reported
`RejectedBankEnvelope` / `RejectedBankTenantException`, source
`CoreBanking.Accounts.Api`, and the account queue names. The mapper had cleared
the tenant before master-store quarantine. Its generic exception text did not
identify the failing predicate. These four investigation messages are not the
original smoke's single dead letter; none was replayed or discarded.

The integration tests and probes shared the local Podman machine, and no
volumes were deleted. Later AppHost readings therefore are not a pristine
replay of the original empty-store run.

The original rejected envelope and its store were not retained, and the saved
smoke evidence contains no specific rejection predicate. Therefore the exact
cause of the original single rejection is still **unproven**; the generic
exception is not enough to distinguish tenant, publisher, actor, or contract
validation. No tenant/publisher checks were relaxed and no replay/discard
action was taken.

The Event Store Explorer's `Idle` state is consistent with a shard that has
caught up; it is not, by itself, evidence of lag. The prior screenshot's
“Awaiting first event”/no-activity labels still conflict with the API's
position-1/target-1 response, but the original database is gone, so the exact
CritterWatch store/tenant mapping cannot now be re-queried. The API freshness
test passes; no CritterWatch package/UI behavior was changed.

To make the next fail-closed reproduction actionable, Finance now attaches
allowlisted validation failure codes (for example `actor-user-name` or
`tenant-issuer-allowlist`) to the rejection reason. The codes contain no
message body or header values. The existing generic exception type and
validation policy remain unchanged. `FinanceInvariantTests` passed 11/11 and
the AppHost build succeeded with zero errors (existing package-source mapping
warnings remain). The code names were reordered after the live probe and have
not yet been verified in a fresh live rejection, so the two reproduced flows'
failing predicates remain unknown.

## Verified original-delivery diagnosis — 2026-11-03

This follow-up supersedes the unresolved cause above; it does not change the
historical fresh-clone observations or claim access to its deleted database.
The current working tree was rebuilt with value-free rejection codes before
the original-delivery regression ran against a fresh Aspire-owned store.

### Finance: proven cross-delivery, not an untrusted legitimate publisher

Before the routing fix, an account opened through production HTTP produced
an original `CoreBanking.Contracts.AccountOpened` envelope
`08df39bf-a0ee-87a8-cecf-5fe5c6c00000`. Its extra delivery to
`finance.account-transactions` was quarantined in **finance-master**, with
`RejectedBankTenantException` and exactly these validation failure codes:

- `account-transaction-contract`
- `source-event-id`

Tenant, issuer, actor/user-name, publisher/source and authenticated-service
checks did not report failures for that delivery. The broker's authenticated
AMQP user was accepted by ingress, which sets `authenticated_service_id`
from AMQP `UserId`, not a caller-supplied header. The mapper then attempted
to deserialize the opening body as a transaction because it was on the
transaction-specific listener. Its missing transaction fields and different
source identity failed that contract's predicates.

The producer declared one `accounts.events` exchange using Wolverine's
default **fanout** type. Both Finance queues were bound, so every opening
and transaction fact went to both listeners. The correct original delivery
could commit a valid journal while the extra wrong-contract delivery was
quarantined. This is neither a duplicate missing audit metadata nor an
undesired startup/system message. The original smoke envelope itself is no
longer available; its exact identity cannot be retroactively proven.

The surgical fix publishes Accounts facts to the versioned **topic**
exchange `accounts.events.v2`, with contract-specific Finance binding keys
and an Accruals `#` binding. Versioning avoids RabbitMQ's immutable
exchange-type conflict on retained installations. No guard was relaxed,
publisher forged, tenant defaulted, quarantine discarded/replayed, or
existing outbox destination migrated.

`FinanceOriginalDeliveryTests` now uses original HTTP-created opening and
deposit facts, not test republishes. It checks broker binding keys, both
original message identities, committed journals, durable acknowledgements
and no matching quarantine in master/demobank/harborcu. It failed before
the fix on the exact envelope above and passes afterwards. Diagnostic
helpers are internal, with explicit test-assembly visibility, rather than
new public handler-discovery candidates.

### Projection discrepancy: observed telemetry identity/progress mismatch

One separate current-tree production HTTP opening/deposit flow completed
after the fix (Party registration 201, eligibility approved, Product/version
201 and publication 200, account opening 201, deposit 200). The following
read-only evidence was collected from that same live runtime:

| Surface | Observed | Interpretation |
|---|---|---|
| Authenticated Finance trial-balance API, `demobank` | projection 2, target 2, event-store 2, `isCurrent=true`; balanced two-line result | Tenant projection is caught up |
| Actual `finance-demobank.mt_events` | `gl_journal_posted`: count 2, maximum sequence 2 | Both original facts committed journals |
| Actual tenant `mt_event_progression` | `HighWaterMark`, allocation fence, `StatementReadModel:All`, `TrialBalanceReadModel:All` all 2 | Actual async shard progress is not zero |
| CritterWatch Explorer, visibly selected Finance / `demobank` | high-water 2, store `main`; both projection rows `Idle` / “Awaiting first event” | “Awaiting first event” does not describe the tenant's persisted progress |
| Browser SignalR `all_service_summaries` payload, Finance shard entries | Both projection entries: `storeUri=marten://main/`, empty `tenantId`, empty `databaseIdentifier`, sequence 0, mode Idle. High-water entry: same store URI, `databaseIdentifier=demobank`, sequence 2, Continuous | Payload mixes unqualified projection status with tenant-qualified high-water progress; mismatch exists before row rendering |
| Master and both Finance tenant dead-letter tables after the fixed flow | 0 / 0 / 0 | This flow did not create Finance quarantine |

The Explorer receives this data via its SignalR `ReceiveMessage` stream,
not a per-tenant projection-statistics HTTP GET. The selected tenant was
confirmed in the visible selector; a URL query parameter alone was not
treated as proof. Reload also left the selector at “Select a tenant”
despite retaining `tenant=demobank` in the URL, so selection was explicitly
reapplied before reading the table.

This narrows the remaining discrepancy to CritterWatch 1.0.1 monitoring
identity/progress aggregation or its integration with per-database Marten
tenancy (Marten 9.50.3 / Wolverine 6.51.1). Package-internal causality is
**not established** by the available source/payload evidence. It is not
proof that a different store was queried, nor that an idle daemon is stale.
No production monitoring workaround, package update, licensed action or
third-party issue submission was made. An upstream/integration investigation
can use the safe mapping rows above without business payloads or credentials.

### Validation and cleanup

- Current AppHost build: zero errors; pre-existing NU1507 warnings.
- Final combined targeted run: **16/16 passed**, 53.82 seconds: Finance
  invariants 11, broker tenant isolation 2, original outbox delivery 1,
  audit propagation 1 and existing GL transaction integration 1.
- No full 367-test suite was run in this diagnosis block.
- Both the manual AppHost and regression fixture were stopped/disposed.
  Final verification found no listeners on 18080–18087 / 15888 and no
  running Podman containers. No volume deletion/reset was performed.
- Historical quarantines were not opened, replayed or discarded. No secrets
  or complete envelopes were included in this report; no UI/spec or Squad
  state changes, commits or pushes were made by this diagnosis.

## Routing-wide gate and cached-package trace — 2026-11-03

The original-delivery regression now selects each typed fact by this test's
account identity rather than asserting the global capture count. It asserts
the opening's source header equals the HTTP-created account ID and the
deposit's source header/body equals the HTTP-returned transaction ID. It
still never republishes captured messages. Aspire collections are serialized;
the identity filtering also avoids unrelated scheduled facts making the
capture assertion brittle. Ingress now evaluates its validation failure list
once and throws the existing contract-specific exception message when that
list is nonempty; the handler's independent guard remains unchanged.

A repository-wide `accounts.events` search found two further current
documentation references (the demo opening script and topology prose), now
updated. Production publishers and test capture bindings all use v2.
Two current top-level README prose references remain at lines 586 and 660;
they were deliberately not edited because that file is excluded by the
coordinator's concurrent-ownership instruction. Its owner should change
both to the v2 topic/key description before commit.
Unversioned references retained in the E0 validation, completed implementation
plan, E12 reproduction history and explicit old-exchange migration warning
are historical evidence, not active broker destinations. No UI/spec or
top-level README was modified.

### Projection zeroes: provider contract mismatch established statically

The following bounded trace used the already-installed package XML and
reflection over cached IL, with the existing SDK only. No package install,
source download, new runtime or licensed action was required. Diagnostic
scratch files were removed after inspection.

1. `Wolverine.CritterWatch` **1.0.1**,
   `EventProgressionPoller.PollProgressionAsync` calls
   `IEventStore.GetProjectionStatusesAsync(CancellationToken)` **without a
   database/tenant argument** (async state-machine IL 0x034d–0x0359).
2. `Marten` **9.50.3**, `DocumentStore`'s tenant-less overload forwards null to
   the tenant overload. For non-single-database cardinality with null tenant,
   the implementation returns `registryOnlyStatuses()` without a database
   read (state-machine IL 0x0011–0x003b).
3. `registryOnlyStatuses()` constructs each registered `ShardStatus` with
   `Unknown` state and **two literal zero sequences** (IL 0x005a–0x0064).
   The installed XML explicitly says: “The sequences are 0 because none was
   read — NOT because a shard has never run”; it directs callers to the
   database-scoped overloads for real progression.
4. The monitor poller takes that `ProcessedSequence` and emits
   `ShardStateSnapshot.RegisteredIdlePatch` with the store URI, null tenant
   and `singleDatabaseIdentifier` (IL 0x0568–0x05a6). The identifier is only
   provided for a single-database store, not this Finance multi-database
   registration. `RegisteredIdlePatch` maps it to `Idle` /
   `RegisteredIdle`; it does not recover the tenant's real progress.
5. Separately, `PollOrphansAsync` reads each actual database's
   `AllProjectionProgress` and emits `DatabaseHighWaterMark` with that
   database identifier (IL 0x03aa–0x03ce). Its orphan detection excludes known
   registered shard names; that scan is not a replacement tenant-scoped
   status read for those registered projections.

This explains the captured browser payload precisely: unqualified registry
projection zeroes beside a `demobank`-qualified high-water of 2. These are
**not projection metadata read from Finance master**; the zeroes are
synthetic registry values with no progression read at all. The browser's
visibly selected `demobank` cannot turn those store-global samples into
tenant-scoped progress. The payload already has the missing identity/zero
before the Explorer renders it, so this is not just an idle-label
interpretation. Conversely, `Idle` alone remains normal after catching up.

The integration's use of the tenant-less provider contract is now established,
superseding the earlier package-internal uncertainty. The appropriate package
fix is database-scoped status collection with matching database identity;
no private-data external issue was posted and no application workaround was
added. Exact frontend selection/fallback internals were not needed to prove
the upstream loss and were not claimed as inspected.

### Expanded routing/provenance validation result

The requested combined selector passed **48/48**, zero failures, in
**4.5205 minutes**, with the single-evaluation ingress mapper and strengthened
source-identity regression compiled in:

| Class | Passed |
|---|---:|
| `FinanceOriginalDeliveryTests` | 1 |
| `BrokerTenantIsolationTests` | 2 |
| `ServiceProvenanceTests` | 21 |
| `AccountTransactionTests` | 10 |
| `AccrualBatchTests` | 2 |
| `MonthEndCapitalizationTests` | 1 |
| `FinanceInvariantTests` | 11 |

This includes original opening/deposit delivery, lifecycle transitions,
daily account accrual posting and month-end capitalization through the
Accounts fact publication paths / Accruals wildcard binding, alongside
negative broker-principal/actor/tenant/publisher cases and valid service
identity cases for both banks. The development-fault accrual collection
and standard Aspire collection completed serially on their own disposable
resources. No full suite was run.

Final `git diff --check` passed; both fixtures disposed their resources.
There were no remaining listeners on 18080–18087 / 15888 and no running
Podman containers. No processes outside those fixtures were terminated;
no volumes were deleted or purged.

### Package-upgrade follow-up

The pre-upgrade diagnosis and observations above are preserved as historical
evidence. The stable package upgrade and post-upgrade tenant-position
verification are recorded separately in [E13](e13-package-upgrade.md).
