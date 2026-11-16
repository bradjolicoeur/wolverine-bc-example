# Core Banking integration tests

## Account-reference regression validation — 2026-11-14

The full `dotnet test CoreBanking.slnx --no-restore` run passed **747/747**
with no failures or skipped tests: CoreBanking **611**, Contracts **67**, and
Portal **69**. It ran with `ASPIRE_CONTAINER_RUNTIME=podman` and no competing
AppHost. Existing `NU1507` package-source warnings remain.

The fixes include reference-event balance watermarks and recorded-time replay,
excluding allocator streams from balance readiness, and keeping account-event
assertions consistent with opening plus reference assignment. Daily/month-end
workflow replay tests use fresh HTTP admission keys with unchanged business
keys, and require durable processing before asserting no additional writes.

Direct local HTTP walkthrough checks also passed for account opening, EOD and
daily accrual, recorded-time balance and automatic retry recovery, all 25 role
checks, and USD/CAD/EUR month-end capitalization/replay and Finance close.
The walkthroughs now include required product fields and HTTP admission keys;
ops Finance reads follow the existing ops/auditor policy, not an auditor-only
expectation. Validation-owned AppHosts and containers were stopped afterward.
This does not cover the optional historical portal fixture, browser PKCE,
optional statement issuance, or the pending-inbox visual capture during retry.

The default Aspire fixture starts `CoreBanking.AppHost` once for its serialized
test collection and disposes it after the suite. `AccrualBatchTests` uses a
separate serialized Aspire collection with `DemoFaults:Enabled=true` passed
only to that test AppHost; all other test AppHosts keep the development fault
routes disabled. `DevelopmentFaultRouteTests` verifies the default-off
behavior. Both fixtures pass their setting explicitly to AppHost configuration
and to the Finance/Accruals resource environments, so an inherited
`DemoFaults__Enabled` cannot change either fixture's intended mode. The
collections are not run in parallel because the AppHost uses
fixed local ports. Credentials are loaded from the disposable identities in
`realms/*-realm.json` at runtime and are not duplicated in test source or
output. Each AppHost starts its own transient PostgreSQL, RabbitMQ and Keycloak
resources.

On macOS with the `aspire-rosetta` Podman machine running:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj
```

Use Docker by omitting those two environment settings. Run the suite without another AppHost instance: the local issuer and service ports are fixed. xUnit v3 3.2.2 runs on .NET 10 through the Visual Studio adapter. Aspire-backed tests use serialized collection fixtures; readiness waits and Finance projection polls have bounded deadlines. Finance health and authenticated trial-balance probes use a 20-second per-request timeout, while projection freshness retains its 90-second condition bound. Restart and isolated-harness recovery tests verify the authenticated Finance route after their lifecycle transition. The fixture honors the inherited `ASPIRE_CONTAINER_RUNTIME` setting instead of forcing Docker or Podman.

Coverage includes Accounts health, discovery issuer, anonymous/authenticated ping, tampered signature rejection, CritterWatch HTTP response, teller account creation/readback, auditor/anonymous denial, Accounts event actor/issuer/tenant metadata, and one balanced Finance journal. Database assertions use Aspire-resolved connection strings without logging credentials. E7 additions below cover HTTP idempotency, duplicate broker delivery, transient retry and error-queue replay; their live validation remains Backend-owned.

`FinanceOriginalDeliveryTests` opens and deposits through production HTTP and
observes the original durable-outbox broker deliveries, without republishing
captured facts. It checks contract-specific Finance topic bindings, both
original envelope identities, committed journals and inbox acknowledgements,
and absence of those exact identities from Finance master and both tenant
quarantines. Replay/idempotency tests alone cannot detect an additional
wrong-contract delivery caused by an overly broad exchange binding.

Fast identity registry checks can run without containers:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --filter FullyQualifiedName~BankTenantRegistryTests
```

`SyntheticTestData` supplies fixed synthetic tenant/time defaults and stable
purpose-scoped IDs for domain fixtures. Its unique resource-name helper remains
random by design for shared Aspire scopes and queues; persisted replay identity
must instead be reused explicitly. `DemoIdentity` accepts only the
`demobank` and `harborcu` realm fixture names copied from `realms/*-realm.json`.
Imported fixture credentials are used in memory for local test authentication;
tests do not read `.env` files or require production credentials.

The [2026-11-01 bounded fixture audit](../../docs/validation/e9-domain-tests.md#deterministic-fixture-gate-reconciliation--2026-11-01)
found no incidental business-clock gap in the current fast/domain command
slice. This is not a claim that all fast helper calls or integration tests are
deterministic: the helper contract deliberately verifies random scope
uniqueness, while live JWT expiry, due recurrence/current bank calendar,
historical period/replay bracketing and infrastructure deadlines retain their
documented live-time boundaries. Brad explicitly accepted those exceptions on
2026-11-01, closing the scoped E9-S1 fixture checkbox without claiming all tests
are wall-clock-free or production fact stamping is deterministic. Brad
subsequently accepted the current fast guards plus real-persistence command
integration coverage as the example's completed E9-S1 scope on 2026-11-01.
Finance/Accruals production HTTP
coverage is recorded separately below; this fixture reconciliation did not
change handler clock architecture.

### Accepted E9-S1 example scope — 2026-11-01

E9-S1 is complete for the accepted combination of documented fast
invariant/precondition guards, real-persistence command integration tests,
production Alba HTTP coverage across all five contexts for both banks, and
the accepted synthetic fixture/live-clock exceptions. The accumulated
unfiltered Release run passed **367/367**, with **0 failed/skipped/not
executed**, in **14m24.07s**; contracts passed **64/64** and the current CI fast
selector **123/123**. See the [accepted disposition and
limits](../../docs/validation/e9-domain-tests.md#accepted-e9-s1-example-scope--2026-11-01).

This is not exhaustive offline unit coverage of every command, separate
per-context test projects, universal clock injection, a full token/role/route
cross-product matrix, visual browser automation or licensed CritterWatch
operator validation. Production HTTP hosts disable external transports:
queued `202` responses do not prove workflow completion or broker delivery.
Persisted command flows and real broker durability have separate integration
evidence; synthetic-claim Alba cases do not validate JWTs.

`PartyDomainInvariantTests` directly exercises the synthetic KYC decision and
the production Party event application that maps approval/rejection to
eligibility state. `DepositAccountInvariantTests` applies fixed synthetic
account facts to verify balances, held/available funds, lifecycle state, and
that rejected interest capitalization does not mutate the aggregate. Both
classes use the shared fixed date/time and purpose-scoped IDs; they require no
AppHost, database, broker, KYC service, credentials, or wall-clock values.

`AccountCommandPreconditionTests` invokes the pure precondition checks used by
the production transaction and lifecycle commands against actual
`DepositAccount` instances. It covers loaded-account absence, currency/state,
available-funds and hold boundaries, product-term availability, lifecycle
transition rules, and close gates. `AccountReadAccessInvariantTests` directly
checks the production customer-to-Party ownership predicate.
`ProductCommandPreconditionTests` exercises the production publish-version
guard for missing, retired, repeated and out-of-order versions. These tests do
not fake Marten sessions or claim to prove persistence/transaction behavior;
the Aspire-backed command tests remain the evidence for persisted no-write
rejection.

`ProductTermsInvariantTests` checks the production `ProductTerms.IsValid`
boundaries and rejects unsupported currencies, rates, fee rules, day-count
conventions and rounding policies. `ProductDomainInvariantTests` applies
fixed draft, terms, publication and retirement facts to the production
`DepositProduct` aggregate. It verifies event application and state; the fast
publish-command guard is covered separately, while effective-date version
definition and persisted lifecycle behavior remain covered by the
Aspire-backed `ProductCatalogTests`.

Run the isolated domain and command-precondition slice with:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-restore \
  --filter 'FullyQualifiedName~PartyDomainInvariantTests|FullyQualifiedName~DepositAccountInvariantTests|FullyQualifiedName~AccountCommandPreconditionTests|FullyQualifiedName~AccountReadAccessInvariantTests|FullyQualifiedName~ProductTermsInvariantTests|FullyQualifiedName~ProductDomainInvariantTests|FullyQualifiedName~ProductCommandPreconditionTests' \
  --verbosity quiet
```

`AccrualDomainInvariantTests` checks the production account snapshot's
business-date balance and latest-input selection, then applies fixed daily and
capitalization facts to the production batch aggregates. It covers checkpoint,
acknowledgement, completion and duplicate-acknowledgement/application state.
The production handler now calls the same internal pure `AccrualCalculation`
used by these tests for Actual/365 vs Actual/360, interest midpoint rounding,
non-positive inputs and fee rounding. Its friend-assembly visibility is
limited to `CoreBanking.Tests`; no persistence or transport is replaced.
`AccrualBatchTests` remains the integration evidence for end-to-end leap-day
selection and posting/replay behavior. Its dedicated fixture explicitly opts
in to development fault routes; this does not change the default fixture or
the default-off route regression. Product fee validation separately
requires cent precision, so the helper's half-cent fee case is a calculation
unit case, not an accepted product-term example.

Run the infrastructure-free helper contract with:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~SyntheticTestDataContractTests' --verbosity quiet
```

`AccountAuthorizationHttpTests` uses Alba 8.5.3 with a test-owned in-memory host,
outside the Aspire collection. It discovers the production Wolverine.HTTP
`GetAccountEndpoint` and `GetTenantAccountEndpoint` types and uses the production
`AddBankAuthentication` registration. Anonymous reads must return `401` with the
expected `WWW-Authenticate: Bearer` header, match the real route and retain its `AccountRead` policy.
An unknown-route control must return `404` without a `WWW-Authenticate` header. Persistence
resolution and identity-discovery HTTP calls fail immediately if attempted.

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccountAuthorizationHttpTests' --verbosity quiet
```

This narrow host does **not** execute Accounts `Program`, register Marten,
RabbitMQ, realm readiness, or resource setup. Accounts' full startup still
requires live database/broker configuration; its startup wiring is not proved
by these tests. This Alba test slice requires no Accounts service-source
changes. It requires no AppHost, fixed ports, credentials, database, broker,
identity provider, or fixed waits. See
[E9 validation](../../docs/validation/e9-domain-tests.md#alba-http-validation--2026-10-29).

`AccountProductionHttpTests` supplements that fast slice with a shared
`AlbaHost.For<AccountsProgram>` executing the **production Accounts Program** in
process. It belongs to the serialized Aspire collection, not the fast selector.
The existing fixture supplies its disposable PostgreSQL resources and Keycloak
realms. A unique fixture-owned schema isolates Marten events, projections and
Wolverine durable storage in the Accounts master and both tenant databases.
The in-process host disables external Wolverine transports and runs in solo
mode, so only the external Aspire Accounts process consumes production Rabbit
queues. No broker delivery or clustered durability coverage is claimed.

Production realm readiness, authentication, authorization, resource setup and
all Wolverine.HTTP endpoint discovery remain enabled. The test-host assembly
override points discovery at Accounts instead of the test runner; no routes
are replaced or filtered. Accounts already exposes a public partial `Program`;
the project-reference alias distinguishes it from other referenced entry points.
Development mode is the existing local-HTTP issuer configuration, not an auth
bypass. Real Keycloak-issued tokens pass the production JWT validators.

Setup appends synthetic domain `AccountOpened` facts through the host's real
tenant-scoped Marten sessions; it does **not** call account opening or synthesize
HTTP responses. Both banks deliberately share one account ID with different
amounts, currencies, product terms and owner parties. Assertions cover successful
scoped/unscoped reads for all five roles, complete response fields and validated
canonical tenants; persisted unknown-account `404`; anonymous and tampered
signature `401`; service-without-read-role and foreign/unknown-tenant `403`;
customer ownership hiding and staff access; and cross-database non-disclosure.
Both production write routes additionally enforce anonymous `401`, customer
`403` and teller validation `400`, without adding events. Successful writes and
other contexts' HTTP surfaces are not covered by this Alba fixture.

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~AccountProductionHttpTests|FullyQualifiedName~AccountAuthorizationHttpTests|FullyQualifiedName~PlatformSmokeTests' --verbosity quiet
```

The host is disposed before its three owned schemas are dropped and their
absence checked; the shared Aspire fixture then disposes its resources.
Connection strings and bearer tokens stay in memory, application log providers
are disabled for this in-process host, and assertions do not dump response
bodies or authorization headers. See the
[production-host evidence](../../docs/validation/e9-domain-tests.md#production-accounts-alba-and-persistence--2026-10-31).
CI's CoreBanking shards include this class.

### Production Party and Products HTTP coverage

`PartyProductProductionHttpTests` adds **13 cases** (six two-bank theories and
one startup/route-registration check). `PartyProductProductionHttpFixture`
starts the actual public Party and Products `Program` entrypoints through Alba,
using project-reference aliases, the existing Aspire databases and real
Keycloak tokens from `IdentityProbe`. No new authentication fixture, login flow,
package, production route or behavior is introduced.

Both hosts retain production JWT validation, realm readiness, tenant routing,
Marten persistence, local handlers and async projections. A unique per-run
schema isolates events, documents and Wolverine storage in the two masters and
four bank databases. Hosts run solo with external transports disabled:
the shared Aspire processes remain the only production Rabbit consumers.
These tests do **not** assert cross-context broker delivery.

For both banks, tests cover Party registration, profile replacement/readback,
customer-owned profile access, onboarding and KYC; Products draft, version
definition, publication, effective-date catalog selection and retirement.
They verify persisted state, foreign-bank absence, anonymous/tampered-signature
`401`, relevant role and foreign/unknown-tenant `403`, missing resources `404`,
invalid input/idempotency keys `400`, duplicate Party and product-date conflicts
`409`. Only tenant-scoped routes exist; unscoped GETs return `404`.
After local work and relevant projections settle, read-only/denied/error calls
compare digests of stable business, event and outgoing-outbox rows across all
six isolated databases. Digests avoid printing serialized envelopes on failure.
Disposal drops only the owned schema and verifies its absence in each database.

Verified combined production HTTP/context selector:

```sh
dotnet build CoreBanking.slnx --configuration Release --no-restore --verbosity quiet
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~PartyProductProductionHttpTests|FullyQualifiedName~PartyProfileTests|FullyQualifiedName~ProductCatalogTests|FullyQualifiedName~AccountProductionHttpTests|FullyQualifiedName~AccountAuthorizationHttpTests' \
  --verbosity quiet
```

Final run on 2026-11-01: **108 passed, 0 failed, 0 skipped**, adapter duration
**1m38s** (113 seconds wall time). Breakdown: new Party/Products 13, existing
Party profiles 39, Product catalog 16, production Accounts 24, synthetic-claim
Accounts authorization 16. Release build passed with **17 NU1507 warnings,
0 errors**, 0.85 seconds on the final incremental check. An earlier combined
run passed the same 108 cases in 1m40s; the final run includes the added
tampered-signature and malformed-key assertions. Initial compilation errors in
the new test code were corrected before either successful run.

CI's CoreBanking shards include these tests. No full suite was rerun after this block;
the historical 341/341 result is not post-change evidence. The later
accumulated full suite passed 367/367, and Brad accepted the completed E9-S1
example scope described above. See the
[route matrix and cleanup evidence](../../docs/validation/e9-domain-tests.md#production-party-and-products-alba-http--2026-11-01).

### Party directory concurrency regression coverage

`PartyDirectoryConcurrencyTests` adds six deterministic PostgreSQL tests alongside
`PartyDirectoryTests`: profile replacement versus KYC, KYC versus profile
replacement, and backfill versus a live profile replacement, each with an existing
and a missing directory document. Profile/backfill tests use a test-only proxy
around real Marten sessions to commit after the source read completes. KYC tests
invoke the actual production handler through a scoped Wolverine `IMessageBus`;
a test-only Marten save listener commits the competing profile transaction after
KYC's reads and before its save. There are no timing sleeps or production hooks.

All three writers load the directory and its optimistic version **before** reading
Party/profile state. An existing directory update then conflicts if another writer
commits in that window. A missing directory uses `Insert`, not an unversioned upsert,
so concurrent initialization also conflicts without overwriting the winner. Profile
and backfill retry in fresh sessions; KYC uses Wolverine's fresh transactional retry.
The KYC invocation exercises the production `Program` retry policies for both
`ConcurrencyException` and `DocumentAlreadyExistsException` (including wrapped
failures), asserting two distinct Marten sessions before a successful return.
Replay verifies exactly one screening/completion and preserved profile names/locality.
Profile and hosted backfill already catch both conflict types, including aggregates,
in their own bounded fresh-session loops; backfill is not a Wolverine handler.
Removing only the insert-conflict policies makes the missing-directory KYC case
fail while the existing-directory case passes. Backfill also verifies a repeated
reconciliation is harmless.

```sh
dotnet test tests/CoreBanking.Tests --no-restore \
  --filter 'FullyQualifiedName~PartyDirectory' --verbosity quiet
```

Tester insert-conflict revision validation on 2026-11-04: solution build passed;
directory **9/9** (concurrency **6/6**), all Party-related tests **91/91**,
contracts **67/67**, exact CI fast selector **143/143**, with zero failures/skips.
The policy-removal mutation failed only the missing-directory KYC case; policies
were restored before final validation. These are fixture-driven tests, not a
separate live Aspire/demo run.

Revision validation on 2026-11-04: directory **9/9** (including six new races),
all Party-related tests **91/91**, contracts **67/67**, and the exact CI fast group
**143/143**, all with zero failures/skips. The solution build passed. Temporarily
restoring the rejected source-before-directory ordering made **all six** new race
tests fail; the correct ordering was restored before final validation. These are
fixture-driven test runs, not a separate live AppHost/demo run.

### Production Finance and Accruals HTTP coverage

`FinanceAccrualsProductionHttpTests` runs the actual Finance and Accruals
`Program` entry points through Alba, reusing the shared production-host setup
used by Party and Products. It uses real Keycloak-issued JWTs, fixture-provided
PostgreSQL and unique per-run Marten/Wolverine schemas in each context's master
and two bank databases. Finance read fixtures seed synthetic journals, a closed
period and a statement through the production Marten store, then wait for the
actual trial-balance and statement projections before HTTP assertions.

Both banks verify discovered routes/readiness, persisted trial-balance
freshness, period and statement responses, missing-resource and
cross-tenant-isolation `404`s, and representative anonymous `401`, role or
tenant `403`, and invalid-input `400` responses. Finance period-close and
statement-issue endpoints plus Accruals daily and Development-only month-end
triggers are exercised as queued `202` responses. Tracked envelopes verify
tenant and initiator/audit metadata. A `202` is not treated as a completed
close, issued statement, or accrual run; these in-process hosts disable
external Wolverine transports, so no duplicate Rabbit consumers or broker
delivery claim is made. Read-only and rejected calls compare stable
business/event/outbox digests across the isolated databases. The daily and
month-end commands use fixed October 2026 synthetic dates; no shared fixture
account or month-end identity is reused.

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-restore \
  --filter 'FullyQualifiedName~FinanceAccrualsProductionHttpTests|FullyQualifiedName~PartyProductProductionHttpTests|FullyQualifiedName~AccountProductionHttpTests' \
  --verbosity quiet
```

Final combined selector on 2026-11-01: **44 passed, 0 failed, 0 skipped**;
the test adapter reported **17 seconds**. The production Finance/Accruals class
contributed 7 cases (both-bank persisted reads, policy/validation and queued
triggers, plus route/readiness discovery); Accounts contributed 24 and
Party/Products 13. Release build completed with **0 errors** and **16 NU1507
package-source warnings**. No full suite was rerun at that stage: the historical 341/341
result predates this block. CI's CoreBanking shards include the class. The subsequent
accumulated unfiltered run passed 367/367.

Both in-process hosts are disposed before the fixture drops and verifies its
owned schema in all six Finance/Accruals databases. Aspire disposes its own
topology; no process or shared container was manually stopped. At
2026-11-01 12:24 EST, guarded ports `18080–18087` and `15888` were clear and
`podman ps -a` showed no containers. Connection strings and tokens remain
in-memory and are not written to logs or evidence. See the
[Finance/Accruals evidence](../../docs/validation/e9-domain-tests.md#production-finance-and-accruals-alba-http--2026-11-01).

Browser OIDC flow automation remains separate. E11 signed expiry/audience and full access-matrix tests are described below; live execution remains Backend-owned. E7 retry/replay tests use the real broker and durable database state rather than an in-process tracked session. CritterWatch assertions cover the free HTTP shell only, not licensed operator actions.

## Continuous integration (E9-S2)

[Core Banking CI](../../.github/workflows/core-banking-ci.yml) runs on pull
requests, pushes to `main`, and manual dispatch with only `contents: read`
repository permission. It uses SHA-pinned checkout, .NET/Node setup and test-report
upload actions. `setup-dotnet` reads the exact SDK version from `global.json`
(currently `10.0.401`); the repository's `latestFeature` roll-forward policy
remains unchanged.

### Temporary automatic-CI test scope

Because automatic GitHub-hosted runs have exhausted runner memory, pull-request
and `main` push checks temporarily omit these **51 CoreBanking cases** from
execution:

- `CoreBanking.Tests.ProcessSlice7Tests`
- `CoreBanking.Tests.PartyProductProductionHttpTests`
- `CoreBanking.Tests.AccountTransactionTests`
- `CoreBanking.Tests.FinanceAccrualsProductionHttpTests`
- `CoreBanking.Tests.ProductAccountOpeningTests`
- `CoreBanking.Tests.MonthEndCapitalizationTests`

These are explicit class-name exclusions in the shard generator, not xUnit skips
or test edits. The script verifies that each named class is discovered and reports
its excluded case count. All retained CoreBanking classes remain partitioned
across seven nonempty shards. Automatic CI therefore runs **560 CoreBanking +
67 Contracts + 69 Portal = 696 cases**. The aggregate `build-and-test` required
check still fails if any test shard fails.

To run the **full 747-case suite**, manually dispatch Core Banking CI and leave
`full_suite` enabled (its default). The workflow passes
`--full-suite` to the same shard generator, which includes all six classes and
reports that no tests were excluded. Remove this temporary class list and the
manual/full-suite distinction once the runner-memory issue is resolved and
automatic full-suite CI has been revalidated.

Seven `ubuntu-24.04` GitHub-hosted jobs each restore and build the solution in
Release and verify Docker readiness. Each discovers the CoreBanking test classes
and runs a deterministic, disjoint shard in two sequential test processes; shard
0 also runs all Contracts and Portal tests. The Finance recovery harness runs
alone in its own single-process shard to limit memory
accumulation from repeatedly starting isolated hosts. This includes isolated
unit/Alba tests and `PlatformSmokeTests`; Aspire integration classes are among the
temporary exclusions above. The existing serialized Aspire collections and their
full assertions remain unchanged. The `build-and-test` check requires all shards
to succeed. Separate runners isolate their fixed ports and reduce peak memory per run.
The CoreBanking test step uses workstation GC and a moderate GC memory-conservation
setting for its .NET processes; no hard heap limit is imposed. Build servers are
stopped before testing to release their memory.
The Portal project build runs `npm ci` on a clean checkout, then typechecks and
builds the client. The separate frontend Vitest and browser smoke commands
documented in the root README are not part of this .NET solution test invocation.

The runner uses Docker by default: no Podman path/runtime overrides, external
services, repository secrets or `JASPERFX__LICENSEKEY` are configured. AppHost and
realm settings remain the existing public, synthetic local-only fixtures. Fixed
issuer/service ports belong solely to this runner; never run the full suite
alongside a local/shared AppHost.

Restore explicitly uses only public `nuget.org`. All currently pinned packages,
including CritterWatch 1.1.1 and Wolverine.CritterWatch 1.1.1, are available there.
The previous JasperFx feed returned HTTP 401 and is not required; it is used for
AI skills tooling, not application restore.

```sh
dotnet restore CoreBanking.slnx --source https://api.nuget.org/v3/index.json
dotnet build CoreBanking.slnx --configuration Release --no-restore --verbosity minimal
docker info --format '{{.ServerVersion}}'
dotnet test tests/CoreBanking.Contracts.Tests --configuration Release --no-build --no-restore
dotnet test tests/CoreBanking.Portal.Tests --configuration Release --no-build --no-restore
# Temporary automatic-CI scope:
for shard in 0 1 2 3 4 5 6; do
  filters="$(python3 scripts/ci/test_shard_filter.py "$shard")"
  while IFS= read -r filter; do
    dotnet test tests/CoreBanking.Tests --configuration Release --no-build --no-restore \
      --filter "$filter" -- RunConfiguration.TreatNoTestsAsError=true
  done <<< "$filters"
done
# Full suite (manual workflow_dispatch default):
for shard in 0 1 2 3 4 5 6; do
  filters="$(python3 scripts/ci/test_shard_filter.py "$shard" --full-suite)"
  while IFS= read -r filter; do
    dotnet test tests/CoreBanking.Tests --configuration Release --no-build --no-restore \
      --filter "$filter" -- RunConfiguration.TreatNoTestsAsError=true
  done <<< "$filters"
done
```

CI uses `--configuration Release --no-build --no-restore`, uniquely named TRX
reports for each test project, and `RunConfiguration.TreatNoTestsAsError=true`.
Failures propagate normally; there is no `continue-on-error` or retry masking.
Each shard's overall job timeout is **45 minutes**; restore/build each allow 10
minutes, and the CoreBanking test stage 25 minutes. The overall
deadline also bounds setup and cleanup if several stages consume their limits.
Console output is available in the named Actions steps. TRX files under
`TestResults` are uploaded even after test failures
as `core-banking-test-results-<shard>`, retained for seven days; a failure before tests
may leave no reports. No raw AppHost logs, tokens or memory dumps are uploaded.

### Simplified workflow validation — 2026-11-14

The existing workflow was reused, not duplicated. A fresh copy of the committed
source restored successfully with an empty isolated package directory,
`--no-http-cache --force`, and an explicit NuGet configuration containing only
nuget.org. All 20 projects restored without JasperFx feed credentials or package
version changes. Restore reported existing package vulnerability advisories;
these were not suppressed or addressed by this CI-only change.
The clean Release solution build succeeded with zero errors and existing
warnings. Contracts (67/67) and Portal (69/69) tests passed with the CI test/report
options; concurrent test projects retained separate TRX reports.
YAML parsing, shell syntax and workflow structure were checked locally.
The full local suite previously passed 747/747 (611 CoreBanking, 67 Contracts,
69 Portal); this workflow edit does not claim a fresh full-suite run or a green
GitHub Actions run. Its first updated remote run remains to be verified.

### Configuration validation — 2026-10-29

This closes only the E9-S2 **CI commands/workflow** task. GitHub Actions has **not**
been executed; its first run awaits a push/PR (or dispatch after publication).
Local validation:

```sh
ruby -r yaml -e 'YAML.safe_load(File.read(".github/workflows/core-banking-ci.yml"), permitted_classes: [], permitted_symbols: [], aliases: false); puts "YAML syntax OK"'
git diff --check
```

Both passed. A Ruby-YAML-to-JSON/Python static check also passed: `bash -n` on all
six `run` steps; expected triggers/permissions, SHA-pinned actions, SDK and timeout
settings; three test stages; all 11 fast selectors matching the non-Aspire test
class inventory; the unfiltered full suite including `PlatformSmokeTests`; and
failure/report configuration. These are configuration checks, **not** workflow
execution or fresh test-pass evidence. No AppHost or container was started or stopped.
E9-S2 tracked delivery, retry and error-queue replay coverage is now recorded in
the [validation evidence](../../docs/validation/e9-domain-tests.md#e9-s2-tracked-retry-and-error-queue-replay--2026-10-31).
At that configuration-validation stage, E9-S1 and E8-S2 restart recovery were
still partial. Subsequent evidence closed scoped E8-S2 recovery, the
accumulated unfiltered regression passed 367/367, and Brad accepted the
completed E9-S1 example scope above. These local results do not claim GitHub
Actions execution.


## Verified E0 result (2026-10-19)

`dotnet build CoreBanking.slnx --nologo -v minimal`: **0 warnings, 0 errors**.
The Podman command above: **18 passed, 0 skipped, 0 failed** (about 20 seconds).
Final Accounts and Finance events include subject/actor metadata and nonempty causation,
with matching correlation across contexts and no persisted bearer token.
Pure Finance checks also reject unbalanced journals and mismatched tenant/issuer/publisher/actor context.

Aspire testing defaults to randomized ports. This fixture deliberately overrides
`DcpPublisher:RandomizePorts=false` to preserve the AppHost's fixed local Keycloak
issuer/Authority; otherwise token acquisition succeeds but API discovery calls the
wrong port and returns 401. Do not parallelize this suite with another AppHost.


## E1 two-bank isolation

`TenantIsolationTests` exercises the `demobank` and `harborcu` realm fixtures.
Credentials and client definitions are copied from `realms/*-realm.json` at build time;
the helper accepts a realm and optional fixture client id. Both banks must create/read
an account, produce exactly one balanced Finance journal, and write only their own
Accounts/Finance databases. The other bank's token cannot retrieve that account.
The suite also checks four distinct initialized databases, per-realm token/discovery
issuers, valid scoped reads, cross-bank/unknown scoped-route denials, and signed
mismatched/unknown tenant claims with no writes across either context or bank.
These bad-claim tokens use Backend-owned disposable realm clients, not forged JWTs.

The suite remains serialized with one shared AppHost. Coordinate its run with any
manual backend validation; do not start a second AppHost on the fixed issuer ports.
Fast `TenantProvisioningTests` also reject unknown/retired issuers, conflicting
realm/tenant mappings, missing/swapped/cross-context database configuration and
partial provisioning. Canonical tenant ids are explicitly tested independently of
realm names. Browser callbacks and tracked-session replay remain outside this suite.


`BrokerTenantIsolationTests` captures the actual typed integration envelope on a
unique durable test queue, mutates either its audit tenant header or native envelope
tenant, and republishes it through RabbitMQ to the Finance business queue. A durable
dead-letter row for that precise message id must appear, and business event counts
across all four tenant databases must remain unchanged. Rabbit management credentials
come only from the resolved app model; capture queues are deleted in `finally`.
This verifies poisoned tenant context over the broker. E11 now republishes through
real `accounts-service` AMQP credentials and native `UserId`, preserving these
strict tenant regressions behind the authenticated producer boundary.


## Verified E1 result (2026-10-19)

Backend ran two consecutive fresh full-suite Podman validations after the final
source fix: **47 passed, 0 skipped, 0 failed** in each run (about 22 seconds).
Full solution build: **0 warnings, 0 errors**. Backend confirmed empty Podman
container listings between and after runs, with validation processes stopped.
Tester compiled the additions; Backend exclusively owned live execution.

`TenantSchemaReapplicationTests` additionally seeds both banks, uses the exact shared
production Marten configuration for each context, and reapplies all mapped business
schemas twice on those same live databases. After each pass it compares complete
business event/stream rows and business column/index definitions. This closes the
live-schema reapplication gap without copying schema configuration into tests;
Backend's two final fresh full runs each passed **48/48**, with zero failures/skips
(23 and 22 seconds). Build remained warning/error free. Backend confirmed empty
container and CoreBanking/DCP process checks after validation.

The broker regressions initially exposed an unknown native tenant stalling Finance
before handler dispatch instead of reaching poison storage. They were kept strict.
The source fix validates context at Rabbit ingress and quarantines rejected messages
through the service master durable inbox and a dedicated poison handler, never a
default business tenant session. Both final full runs included these regression cases.


## E7-S2 durability and audit regressions

Seven new tests share the existing serialized Aspire fixture; they do not start an
additional service host:

- `HttpIdempotencyTests` repeats the same `Idempotency-Key` and body, requires the
  original `201` response/account ID and one account stream/journal, rejects a
  changed body with `409` and no business writes, and proves the same key is
  independent in both authenticated banks (including per-bank replay).
- `BrokerDurabilityTests` captures the typed AccountOpened message emitted by the
  committed Accounts outbox on a unique Rabbit queue. It republishes the same
  source event with fresh envelope IDs and waits for each exact ID's durable inbox
  `Handled` acknowledgement before asserting the complete journal event row is
  unchanged. A routed Rabbit publish alone is not treated as processing success.
- Transient tests install a test-owned PostgreSQL trigger scoped to one fresh
  Finance stream ID. It raises SQLSTATE `40001`; a sequence counts attempts even
  when handler transactions roll back. Two failures must retry and commit on the
  third attempt. Persistent failure must exhaust bounded retries into an exact-ID
  `wolverine_dead_letters` row with no partial stream/event. After removing the
  fault, the test marks only that error row `replayable = true` using Wolverine's
  documented SQL recovery operation. The same envelope must become handled and
  commit one journal; another duplicate after replay must remain a no-op.
- `AuditPropagationTests` verifies authenticated username relay, actor/subject,
  issuer, tenant, publisher and stable `source_event_id`, plus matching correlation
  and original-envelope causation in Finance. Spoofed HTTP audit headers and an
  arbitrary nonallowlisted header must not persist. The captured wire envelope,
  both domain events and inbox/outbox/error rows in all six databases are checked
  for Authorization/bearer-token leakage, including decoding bytea envelope bodies.
  Credential assertions deliberately do not print the token on failure.

Capture queues and fault-injection SQL objects are removed in `finally`/async
disposal, including failed tests. All polling has a 90-second deadline and honors
test cancellation. See `docs/validation/e7-durability.md` for Backend's contract.
No existing assertions were weakened.

Compilation verified with `dotnet build tests/CoreBanking.Tests --nologo -v minimal`:
**0 warnings, 0 errors**. Tester did **not** run AppHost or this suite, to avoid
container/port clashes with Backend. These seven tests are written/compiled, not
yet claimed to have passed live; Backend owns coordinated execution.


## E11 identity, role and service provenance regressions

These checkboxes mean **written and compiled**, not live-pass claims. Tester did
not start AppHost or execute the suite; Backend owns coordinated live validation.
All cases use the same serialized fixture and both `demobank` and `harborcu`.

- [x] `IdentityTokenTests.InvalidTokenCannotReadOrWriteEitherBank`: unknown
  issuer (locally generated RSA key, never trusted/imported), real Keycloak-signed
  wrong audience, real 1-second expiry token (wait until `exp + 1s`), and signed
  mismatched tenant claims. Assert exact `401`/`403` on read and write.
- [x] `IdentityTokenTests.ValidRealmTokenCannotUseOtherBanksReadOrWriteRoutes`:
  valid realm A teller token against realm B routes is `403` both directions.
- [x] `AccessPolicyTests.BankRolesEnforceOwnershipReadOnlyLimitsAndCrossBankDenial`:
  customer owns persisted `partyId` matched to signed `party_id`; another party's
  account is `404` on both scoped and unscoped reads. Teller opens; customer-service
  and auditor read only; ops diagnostics are ops-only. All five roles are denied
  cross-bank reads, writes and EOD triggers. Non-ops cannot trigger EOD.
- [x] `AccessPolicyTests.AnonymousDiagnosticsAndOpsOperationsAreDeniedWithoutWrites`:
  protected Finance diagnostics and EOD trigger/read return `401` anonymously.
- [x] `ServiceProvenanceTests.InvalidBrokerProvenanceIsQuarantinedWithoutStateOrOutboxWrites`:
  real Rabbit delivery with overwritten actor, empty actor subject, audit tenant
  mismatch, forged publisher audit, untrusted broker principal, absent native
  identity, fake `user_id`/`broker_user_id` headers, unauthorized `finance-service`
  producer with otherwise valid account-event audit, and cross-bank native envelope tenant.
  Require the exact envelope ID in durable poison storage before comparing state.
- [x] `ServiceProvenanceTests.BrokerRejectsForgedNativeUserIdWithoutStateOrOutboxWrites`:
  an actual AMQP publish authenticated as `accounts-service` cannot claim
  `finance-service`; the broker must close the channel with `406`.
- [x] `ServiceProvenanceTests.ValidAccountsServiceIdentityCanPublishWithinItsBankWithoutLeakingCredentials`:
  actual service connection plus broker-validated AMQP `UserId` commits exactly one
  same-bank journal and receives exact-ID durable inbox acknowledgement. Captured
  envelopes must not contain a `service_token` bearer header.
- [x] `ScheduledServiceIdentityTests.ScheduledEodIsAcceptedAndAuditedAsServiceDistinctFromInitiatingUser`:
  acquire genuine `finance-jobs` client credentials, trigger durable EOD as ops,
  await committed job audit, and assert the service actor is distinct from the
  initiating human with issuer/tenant/correlation/causation, no JWT in the audit,
  and no other-bank event. Job reads enforce ops-only, bank-scoped access.

`IdentityProbe` snapshots complete business event, stream and document rows plus
outgoing envelopes across all six databases. Before a negative operation it waits
for existing outboxes to drain, Accounts balance projections to catch up to their
streams, and both Finance trial balances to report current projection positions.
After rejection it takes a strict snapshot without draining away evidence.
Durable rejection/inbox bookkeeping is allowed, never business or outbox writes.
All waits are bounded and cancellation-aware.

`BrokerPublisher` obtains `rabbitmq-accounts` / `rabbitmq-finance` connection
strings from Aspire, never hardcodes service credentials, and uses actual AMQP
native properties with publisher confirms and mandatory routing. The existing E1
and E7 republish helpers now use this trusted principal rather than management API
publishing. Existing journal diagnostics probes acquire ops identities; success,
poison, retry, replay and schema assertions remain strict. Broker service principals
are explicitly multi-bank; they do not authorize tenant mismatches or make relayed
human headers proof of human authority. No bearer token is forwarded in durable
envelopes. Fixture users/claims and routes follow `docs/validation/e11-identity.md`.

Tester-only compilation after all 45 E11 cases were written:
`dotnet build tests/CoreBanking.Tests --nologo -v minimal -p:BuildProjectReferences=false --no-restore`
reported **0 warnings, 0 errors**. Initial ordinary builds also passed; the last
ordinary build encountered Backend's in-progress shared authentication source
imports. Backend must complete a fresh ordinary build and live suite after source
implementation settles. The reference-build flag is compilation evidence only,
not a substitute for that integration validation.

### Final E11 validation (2026-10-20)

Backend reports two consecutive cold full-suite runs: **102 passed, 0 failed,
0 skipped** each; contract tests **5/5**; full solution build **0 warnings,
0 errors**. This supersedes the interim compilation caveats above. The total
includes two additional `FinanceInvariantTests` mutation regressions requiring
trusted actor kind and authenticated service context. Backend confirmed empty
Podman resources and released ports after validation. Tester did not run AppHost
or the suites.

## E2 Party onboarding coverage (written and compiled; live suite owned by Platform/Backend)

The checkboxes below mean the test is written and compiled, not that Tester ran the
Aspire suite. Platform/Backend own its live execution and cleanup.

Party registration, KYC, async status projection, broker publication, tenant
isolation, and account eligibility are covered in the existing serialized
`CoreBanking.Tests` Aspire suite. No separate `CoreBanking.Party.Tests` or Alba
project was added: these acceptance cases require real Keycloak roles, Party and
Accounts Marten databases/daemon, RabbitMQ delivery, and cross-context account
opening. Reusing Aspire proves that full boundary without duplicating a test-host
replacement seam or starting a second application runtime. A pure fixture test
runs in the same project without starting Aspire.

- [x] `PartyOnboardingTests.RegistrationProjectsDeterministicDecisionAndPublishesNoSyntheticEvidence`
  covers approved/rejected decisions in both tenants, decision reason codes,
  projected version/position, Party event history, actual Rabbit publication, and
  absence of synthetic names/documents/evidence from the integration payload.
- [x] `PartyOnboardingTests.PartyEndpointsEnforceTenantRoleMatrixAndAuditorReadOnly`
  exercises register/read/KYC role permissions for teller, customer-service,
  auditor, customer, and ops.
- [x] `PartyOnboardingTests.SamePartyIdInOtherTenantIsNotVisibleAndCrossBankRoutesAreDenied`
  verifies bank-scoped 404 and cross-bank 403 without persisted changes.
- [x] `PartyOnboardingTests.OnlySameTenantEligiblePartyCanOpenAnAccount` rejects a
  missing, unknown, ineligible, or foreign-tenant party with unchanged Accounts
  and Finance storage, then opens successfully after eligibility propagation.
- [x] `PartyOnboardingTests.PartyRegistrationIdempotencyReplaysSameBodyAndRejectsChangedOrInvalidKeys`
  checks same-key replay, changed-body conflict, invalid-key rejection, and one
  Party stream.
- [x] `PartyBrokerProvenanceTests.InvalidPartyEligibilityBrokerContextIsQuarantinedWithoutBusinessWrites`
  sends invalid publisher, spoofed service identity, mismatched/unknown tenant,
  issuer, actor, and bearer-header variants to both the dedicated eligibility
  queue and the default Accounts queue; exact IDs must reach poison storage with
  no eligibility, account, or Finance business writes.
- [x] `PartyBrokerProvenanceTests.BrokerCannotInjectLocalRegisterPartyCommandIntoPartyControlQueue`
  injects a forged local register command as the Accounts Rabbit principal,
  requires its exact ID in Party master dead letters, and verifies no Party stream
  is created.
- [x] `PartyOnboardingTests.CustomerTokenPartyClaimMatchesSyntheticPartyFixture` and
  `PartyRealmFixtureTests.RealmFixturesValidateAndCustomerClaimsUseTheDeterministicPartyIds`
  verify both token claims and committed realm fixtures match the two explicit
  synthetic party IDs; no parties are pre-seeded.

`PartyProbe` polls the projection state and Accounts eligibility document with
bounded, cancellation-aware waits; it does not use sleeps as pass/fail assertions.
The shared account-open helpers now register and await an approved synthetic
party first, preserving existing account, idempotency, audit, and journal checks.

## E3 product catalog and immutable account terms

The E3 additions are written and compile, but Tester did not start AppHost or run the
Aspire suite; Platform owns the first runtime smoke and Backend owns live integration
validation. Product test setup creates its own tenant-scoped products through the ops
API (the service intentionally has no hidden demo product). The shared `ProductProbe`
selects a published version and explicit business date in existing account-opening
helpers. Existing party eligibility, idempotency, audit, event, and journal assertions
remain intact.

- [x] `ProductCatalogTests.ProductLifecyclePublishesImmutableVersionsOnlyOnEffectiveDates`:
  draft/defined/published transitions, repeat publish, immutable edit rejection,
  strictly later versions, and exact effective-date selection.
- [x] `ProductCatalogTests.InvalidProductTermsAreRejectedWithoutPersistingAProductVersion`
  and `SupportedCurrenciesAndInclusiveRateBoundariesAreAccepted`: supported currency,
  inclusive 0/1 rate bounds, and rejection of invalid currency, rate, fee, day-count,
  and rounding terms without business writes.
- [x] `ProductCatalogTests.CatalogUsesExplicitBusinessDateAndExcludesDraftFutureRetiredAndOtherTenantProducts`
  and `CatalogRequiresAnExplicitValidIsoBusinessDate`: day-before/exact/day-after
  boundaries, future/draft/retired filtering, tenant isolation, and explicit ISO dates.
- [x] `ProductCatalogTests.CatalogAndDetailsEnforceProductRoleMatrix`: ops/teller/
  customer-service/auditor reads; ops-only writes; customer and anonymous denial.
- [x] `ProductAccountOpeningTests.AccountOpeningStoresImmutableTermsAndUsesLaterPublishedVersionsForNewAccountsOnly`:
  complete terms and business-date snapshot readback, old-account immutability after a
  new publication, latest-version selection when `productVersion` is omitted, and
  rejection of an explicitly stale version.
- [x] `ProductAccountOpeningTests.AccountOpeningRejectsMissingRetiredUnknownForeignAndFutureProductsWithoutWrites`:
  product/date eligibility plus strict all-database business/outbox state equality for
  rejected account openings.
- [x] `ProductBrokerProvenanceTests.InvalidProductVersionBrokerContextIsQuarantinedWithoutBusinessWrites`,
  `UntrustedPublisherCannotInjectProductRetirementIntoAccounts`, and
  `BrokerCannotInjectLocalDraftProductCommandIntoProductsControlQueue`: untrusted native
  publisher, forged/mismatched audit context, poisoned ProductPublished/Retired envelopes,
  and local command injection with exact-ID quarantine and no business writes.

`IdentityProbe.OpenAsync` and `DurabilityProbe.OpenAsync`, plus direct account-opening
seeds in `AccountWalkingSkeletonTests`, `TenantIsolationTests`,
`TenantSchemaReapplicationTests`, and `PartyOnboardingTests`, now attach a published
product selection and explicit `asOf` date. The invalid currency case uses `GBP` rather
than `EUR`, because E3 now supports EUR products and account currency.

`dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --nologo -v minimal`:
**0 warnings, 0 errors**. Tester did not run AppHost or the Aspire suite.
