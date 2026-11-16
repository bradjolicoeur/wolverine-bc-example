# E9-S1 — Domain tests and production HTTP validation

**Current disposition:** Complete for Brad's explicitly accepted example
scope on 2026-11-01: current fast guards plus real-persistence command
integration coverage, production HTTP across all five contexts, and the
accepted live-clock fixture exceptions. Earlier partial-scope statements in
the dated execution records below are historical, superseded by the
[accepted disposition](#accepted-e9-s1-example-scope--2026-11-01); their fixture
limitations and observed results remain valid.

## Scope and existing coverage

These bounded slices add fast domain tests in the existing `CoreBanking.Tests`
project, not a new test project or a new infrastructure fixture.
`FinanceInvariantTests` already checks balanced versus unbalanced journals and
Finance envelope provenance. `FinanceJournalRecoveryTests` and
`GeneralLedgerTests` exercise persistence/projections and posting flows through
Aspire. Existing identity and account HTTP tests also use Aspire/HTTP clients;
they are not Alba scenarios. The later
[production Accounts Alba follow-up](#production-accounts-alba-and-persistence--2026-10-31)
adds an in-process production host over the same fixture-owned infrastructure;
it is not part of the fast domain selector.

`GLJournalInvariantTests` adds 18 deterministic cases against the production
`GLJournalTransaction.Apply` and `ValidateForPosting` entry points:

- USD, CAD and EUR journals with three balanced lines preserve amounts and all
  source/audit metadata, including distinct business, source and posting times.
- Missing account identity or posting timestamp, unsupported/lowercase/missing
  currency, null/empty/single-line collections, null lines, missing/empty/blank
  ledger account names, balanced sub-cent amounts, and unbalanced lines are
  rejected for both posting and replay.
- Each invalid case leaves a previously applied aggregate unchanged, including
  its identity, lines, currency and temporal/source metadata.
- A new posting requires a nonempty source event ID, while legacy aggregate
  replay intentionally falls back to the account ID.

`ProductTermsInvariantTests` directly exercises the production
`ProductTerms.IsValid` rule for fee constraints not covered by the existing
HTTP product tests: exactly 100 rules and a 64-character code are accepted;
101 rules, a 65-character code, a sub-cent amount, and a null rule collection
are rejected.

The selected classes are outside `AspireCollection`; these checks require no
external services, credentials or fixed waits and do not start an AppHost,
container, browser, Keycloak, broker or database. No user-owned resources were
stopped or modified.

## Validation — 2026-10-28

Build and focused test run (exit 0):

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~GLJournalInvariantTests|FullyQualifiedName~FinanceInvariantTests' --verbosity minimal
```

Focused repeat after build:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~GLJournalInvariantTests|FullyQualifiedName~FinanceInvariantTests' --verbosity quiet
```

Result: **28 passed, 0 failed, 0 skipped**, comprising 18 new journal cases and
10 existing Finance invariant cases. The build emitted the repository's NU1507
multiple-package-source warnings. `git diff --check` passed.

## Product terms validation — 2026-10-29

Focused run (exit 0):

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~ProductTermsInvariantTests' --verbosity minimal
```

Result: **5 passed, 0 failed, 0 skipped**. This covers the inclusive fee-rule
count/code-length boundaries and rejection of over-limit, sub-cent, and null
fee-rule inputs. The build emitted 16 existing NU1507 package-source warnings
and no errors. `git diff --check` passed.

## Existing domain coverage audit

The E9-S1 domain scenarios below were already implemented and have successful
execution evidence in the listed validation records. The counts are historical
recorded results, not runs from this audit; suites overlap and must not be
summed. No tests, Aspire resources, browser, or AppHost were started for this
review.

| E9-S1 behavior | Candidate coverage and result | Recorded evidence |
| --- | --- | --- |
| Product immutability and account terms snapshots | `ProductCatalogTests` and `ProductAccountOpeningTests`; two cold runs, **155/155 each** | [E3 products](e3-products.md#validation-evidence) |
| Party eligibility gating | `PartyOnboardingTests.OnlySameTenantEligiblePartyCanOpenAnAccount` checks missing, unknown, ineligible, and foreign-tenant parties as well as successful same-tenant eligible opening; two cold runs, **127/127 each** | [E2 party](e2-party.md#final-acceptance-evidence-2026-10-20) |
| Account lifecycle and transaction precision | `AccountTransactionTests` covers state transitions, prohibited actions, close preconditions, and excess precision; two cold runs, **165/165 each** | [E4 accounts](e4-accounts.md#evidence) |
| Accrual rounding and immutable product terms | `AccrualBatchTests.DailyRunsUseImmutableProductVersionsActualDayCountAndRoundingAndReplayOnce`; **1/1**. The E3 full-suite runs also cover product rounding validation. | [E5 deterministic time/accrual](e5-late-corrections.md#evidence) · [E3 products](e3-products.md#validation-evidence) |
| Journal balance and rejection without writes | `FinanceInvariantTests.JournalRequiresBalancedLines`, `FinanceJournalRecoveryTests.PostingPipelineRejectsAnUnbalancedJournalWithoutPersistingAnySideEffects`, and `GLJournalInvariantTests`; recorded focused E9 run, **28/28**, and E6 Finance invariants, **10/10** | [E9 focused validation](#validation--2026-10-28) · [E6 targeted validation](e6-finance-recovery.md#targeted-validation) |
| Recorded-time replay versus business-effective date | `AccountTransactionTests.RecordedTimestampReplayUsesEventTimeRatherThanBusinessDateAndRejectsInvalidTimestamps` and related backdated-posting cases; included in the E4 **165/165** cold runs | [E4 accounts](e4-accounts.md#evidence) |
| Tenant-specific Finance projection lag, recovery and rebuild | `FinanceJournalRecoveryTests` and its `.Statements` partial cover per-tenant rebuilds and independently stopped/recovered trial-balance and statement projections; combined targeted run **8/8**, including both tenant-specific lag cases and rebuild/posting cases | [E6 lag/rebuild evidence](e6-finance-recovery.md#e6-s2-captured-statement-snapshots-and-independent-lag) |
| Deterministic clock and synthetic tenant inputs | `AccrualAndFinanceClockTests` uses a fixed occurrence and manual `TimeProvider`; clock/calendar selector **14/14**. The E2–E6 records document fixture-provisioned tenants and synthetic Party, Product, Account, Accrual, and Finance inputs. | [E5 deterministic time](e5-late-corrections.md#evidence) · [E2](e2-party.md#final-acceptance-evidence-2026-10-20) · [E3](e3-products.md#validation-evidence) · [E4](e4-accounts.md#evidence) · [E6](e6-finance-recovery.md#evidence) |

## Fast Party and Accounts domain tests — 2026-10-31

Two new test classes add direct, infrastructure-free assertions in the existing
`CoreBanking.Tests` project:

- `PartyDomainInvariantTests` checks both synthetic KYC outcomes and their
  production `Party.Apply(PartyScreened)` eligibility state (`Eligible` or
  `Ineligible`), preserves the registered onboarding-case link, and confirms
  the onboarding case applies its completion fact and non-synthetic input is
  rejected before a decision is returned. This verifies only the local
  synthetic fixture rule and aggregate event application, not real KYC or
  persistence-backed onboarding idempotency.
- `DepositAccountInvariantTests` applies deterministic opening, deposit,
  withdrawal, hold and release facts and checks current, held and available
  balances. It also checks freeze/unfreeze, dormant/reactivated and closed
  states, and that the aggregate's supported rejection for capitalization
  above accrued interest leaves balance, accrued interest and business date
  unchanged.

These are direct event/aggregate behavior tests using `SyntheticTestData` fixed
dates, timestamps and purpose-scoped IDs. They require no Aspire host, database,
broker, external KYC service, credentials or wall clock. The Accounts aggregate
applies event facts. Its separate transaction and lifecycle command
preconditions were subsequently extracted as internal pure checks over the
loaded aggregate; see the fast command-precondition evidence below. Existing
E4 integration tests still prove the API status and persisted no-write behavior.

Validation — **2026-10-31 16:33 -04:00**:

The combined Party/Accounts and existing fast invariant selector (Release
configuration, build included) passed **39/39**, with 0 failed and 0 skipped:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-restore \
  --filter 'FullyQualifiedName~PartyDomainInvariantTests|FullyQualifiedName~DepositAccountInvariantTests|FullyQualifiedName~GLJournalInvariantTests|FullyQualifiedName~FinanceInvariantTests|FullyQualifiedName~ProductTermsInvariantTests' \
  --verbosity quiet
```

The complete local CI fast selector also passed **96/96**, with 0 failed and 0
skipped. It uses the same class filter as the `Fast isolated unit and Alba tests`
step in `core-banking-ci.yml`; no Aspire collection, AppHost or container was
started:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~BankTenantRegistryTests|FullyQualifiedName~TenantProvisioningTests|FullyQualifiedName~FinanceInvariantTests|FullyQualifiedName~GLJournalInvariantTests|FullyQualifiedName~ProductTermsInvariantTests|FullyQualifiedName~PartyDomainInvariantTests|FullyQualifiedName~DepositAccountInvariantTests|FullyQualifiedName~SyntheticTestDataContractTests|FullyQualifiedName~AccrualAndFinanceClockTests|FullyQualifiedName~AccrualScheduleTests|FullyQualifiedName~PartyRealmFixtureTests|FullyQualifiedName~CritterWatchConfigurationTests|FullyQualifiedName~DevelopmentFaultSwitchTests|FullyQualifiedName~AccountAuthorizationHttpTests' \
  --verbosity quiet
```

The focused build emitted the existing NU1507 multiple-package-source warnings;
there were no build errors. `git diff --check` and explicit trailing-whitespace
checks of both newly added, untracked test files passed.

This substantiates the listed behavior, not a claim that every rule has a fast,
infrastructure-free unit test. The ProductTerms and Finance aggregate slices
above and the Party/DepositAccount slices above are fast/direct; most cited
domain scenarios run in the serialized Aspire fixture. A corpus-wide
deterministic fixture/data-builder and credential-safety contract is not
established by these records.

## Fast Product and Accruals domain tests — 2026-10-31

The existing `CoreBanking.Tests` project now covers additional production pure
surfaces without adding a test project, using persistence fakes, or starting
infrastructure:

- `ProductTermsInvariantTests` directly exercises `ProductTerms.IsValid` for
  currency/rate/day-count/rounding and fee count, code, uniqueness, sign and
  precision constraints.
- `ProductDomainInvariantTests` applies fixed draft, version, publication and
  retirement facts to `DepositProduct`, checking ordered versions and resulting
  state. Applying facts is not a test of the persistence-backed command
  preconditions.
- `AccrualDomainInvariantTests` uses fixed account facts to check business-date
  balances, leap-day inclusion and latest-input ordering. It directly tests
  the internal `AccrualCalculation` used by `RunDailyAccrualHandler` for
  Actual/365 vs Actual/360, both midpoint policies, non-positive input guards
  and fee rounding. It also checks daily completion/posting state, duplicate
  acknowledgement handling, capitalization request checkpointing, duplicate
  application handling and completion state.

The calculator extraction is behavior-preserving: the handler invokes the same
calculation/rounding implementation as before. `InternalsVisibleTo` exposes the
internal calculator only to `CoreBanking.Tests`; no persistence or transport
behavior is stubbed. The sub-cent fee rounding case tests the arithmetic helper
only—`ProductTerms.IsValid` rejects sub-cent fee inputs. Existing Aspire
`ProductCatalogTests` remain the evidence for persistence-backed product
command ordering, effective-date selection, lifecycle behavior and no-write
rejection; the fast publish guard only tests the decision over an already
loaded aggregate.
`AccrualBatchTests` remains the end-to-end evidence for leap-day selection,
posting and duplicate-run behavior; the new fast checks do not claim those
persistence/message effects.

Focused Release test/build:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-restore \
  --filter 'FullyQualifiedName~ProductTermsInvariantTests|FullyQualifiedName~ProductDomainInvariantTests|FullyQualifiedName~AccrualDomainInvariantTests' \
  --verbosity quiet
```

Result: **26 passed, 0 failed, 0 skipped**. The build reported the repository's
NU1507 package-source warnings; it had no errors.

The updated complete CI fast selector also passed **117/117**, with 0 failed
and 0 skipped, using the same selector now listed in
`core-banking-ci.yml`. No Aspire collection, AppHost or container was started.
`git diff --check` passed.

At this stage, the exposed Product and Accruals pure-surface work was closed,
but broad per-context fast coverage and broader Alba/full-startup coverage
were still partial. Subsequent five-context HTTP validation and Brad's
accepted scope supersede that disposition; these focused results are retained.

## Fast command preconditions — 2026-11-01

The existing `CoreBanking.Tests` project now directly covers selected
persistence-backed command decisions without pretending to simulate Marten:

- `AccountCommandPreconditionTests` invokes the same internal checks called
  after each production command loads its `DepositAccount`. Transaction checks
  cover no account, currency mismatch, frozen-state rejection, exact
  available-balance acceptance and overdraw/over-hold rejection, duplicate or
  missing holds, and missing product terms. Lifecycle checks cover missing
  accounts, allowed/denied transitions, active-hold rejection before the
  nonzero-balance close check, and zero-balance close acceptance. The
  test-built aggregate states use the real `DepositAccount` event applier,
  fixed synthetic dates/IDs and supported product terms. Each decision test
  confirms the precondition function leaves aggregate state unchanged.
- `AccountReadAccessInvariantTests` directly exercises the production
  customer-to-Party ownership predicate for matching, mismatched and absent
  Party claims, missing account ownership, and a non-customer role.
- `ProductCommandPreconditionTests` exercises the production publish-version
  guard: missing product/version (`404`), retired products (`409`), repeated
  publication (idempotent success), rejection of publishing an older version
  after a later version, and acceptance of the newest unpublished version.
  Aggregate state is unchanged by the guard.
- Both checks are internal and production-wired; `InternalsVisibleTo` is
  limited to `CoreBanking.Tests`. No Marten session, event stream, broker,
  query result, transactional write or external service is faked. Existing
  Aspire command tests remain necessary to prove storage, HTTP results,
  idempotency, events/outbox and no-write transaction behavior.

The focused Release build/test selector passed **26/26**, 0 failed and
0 skipped, in **16 ms**:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-restore \
  --filter 'FullyQualifiedName~AccountCommandPreconditionTests|FullyQualifiedName~AccountReadAccessInvariantTests|FullyQualifiedName~ProductCommandPreconditionTests|FullyQualifiedName~PartyDomainInvariantTests|FullyQualifiedName~DepositAccountInvariantTests|FullyQualifiedName~ProductDomainInvariantTests|FullyQualifiedName~ProductTermsInvariantTests' \
  --verbosity quiet
```

The updated complete CI fast selector passed **123/123**, 0 failed and
0 skipped, in **1 s**, with no Aspire collection or infrastructure:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~BankTenantRegistryTests|FullyQualifiedName~TenantProvisioningTests|FullyQualifiedName~FinanceInvariantTests|FullyQualifiedName~GLJournalInvariantTests|FullyQualifiedName~ProductTermsInvariantTests|FullyQualifiedName~ProductDomainInvariantTests|FullyQualifiedName~AccrualDomainInvariantTests|FullyQualifiedName~PartyDomainInvariantTests|FullyQualifiedName~DepositAccountInvariantTests|FullyQualifiedName~AccountCommandPreconditionTests|FullyQualifiedName~AccountReadAccessInvariantTests|FullyQualifiedName~ProductCommandPreconditionTests|FullyQualifiedName~SyntheticTestDataContractTests|FullyQualifiedName~AccrualAndFinanceClockTests|FullyQualifiedName~AccrualScheduleTests|FullyQualifiedName~PartyRealmFixtureTests|FullyQualifiedName~CritterWatchConfigurationTests|FullyQualifiedName~DevelopmentFaultSwitchTests|FullyQualifiedName~AccountAuthorizationHttpTests' \
  --verbosity quiet
```

Because production guard extraction was made, the bounded affected Aspire
integration selector was also run with the existing fixture after confirming
its fixed ports were free. `AccountTransactionTests` and `ProductCatalogTests`
passed **26/26**, 0 failed and 0 skipped, in **1m28s**:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~AccountTransactionTests|FullyQualifiedName~ProductCatalogTests' \
  --verbosity quiet
```

The existing NU1507 multiple-package-source warnings appeared during the
focused build; there were no build errors. `git diff --check` passed.
This evidence is narrow: Party eligibility/onboarding still depends on
tenant-scoped persisted projections, Account opening still queries eligible
Party and published Product documents, and product-term date ordering still
belongs to the persisted command. Their current Aspire tests remain the
evidence; no fast persistence simulation or corpus-wide rule-coverage claim is
made.

## Deterministic fixture gate reconciliation — 2026-11-01

Static review completed at **2026-11-01T10:21:27-05:00** revisited the remaining
E9-S1 clock/tenant/builder checkbox after the fast command-precondition block.
This is a documentation-only audit, not a new test execution.

The current CI fast selector selects **19 classes in 17 C# source files**.
Those selected files contain no direct `DateTimeOffset.UtcNow`/`Now`,
`DateTime.UtcNow`/`Now`/`Today`, `Guid.NewGuid`, `Task.Delay` or `Thread.Sleep`
calls. This source check is not a transitive wall-clock-freedom guarantee:
`SyntheticTestDataContractTests` deliberately calls the helper's random
integration-scope builders to verify uniqueness, and framework/host internals
are not business-time fixtures.

Direct review found no remaining incidental business-time or tenant-input gap
in the bounded domain/command-precondition slice:

- `CommandPreconditionTests`, Party, DepositAccount, Product and Accruals
  domain fixtures already use fixed synthetic dates/timestamps and
  purpose-scoped identities. Exact balance/hold thresholds are asserted
  without sleeps or persistence simulation.
- Finance journal fixtures use either the shared builder or explicit fixed
  identities and distinct historical business/source/posting times. The
  latter distinction is intentional replay coverage, not an incidental clock.
- `AccrualAndFinanceClockTests` supplies a manual `TimeProvider` to the
  production statement revision factory and verifies both original and
  corrected issue times. Its fixed leap-day occurrence and
  `AccrualScheduleTests` cover occurrence-derived dates, daylight-saving
  cutoffs, month-end and delayed handling without waiting for a live calendar.
- Tenant registry/provisioning tests use the synthetic bank registry and
  in-memory mappings; the shared helper already verifies stable construction,
  replay identity, synthetic labels and the disposable realm allowlist.

The latest execution evidence remains **123/123 CI fast tests** and
**26/26 affected Accounts/Product integration tests** from the preceding
block, plus its successful Release build; these are historical results, not
reruns here. No production source, test, CI selector, public API, schema or
accepted clock boundary changed. No AppHost or container was started.

**Gate disposition:** the initial review found the bounded fast/domain fixture
portion satisfied and left the parent checkbox pending a scope decision.
At **2026-11-01T10:38:17-05:00**, this documentation-only follow-up records
Brad's explicit acceptance: “Accept documented live-time exceptions; close the
scoped fixture gate without claiming all tests are wall-clock-free.”
The parent checkbox is now checked for that accepted scoped contract, including
documented live OIDC expiry, due recurrence/current bank calendar, historical
period/replay bracketing, run-isolation and lifecycle deadline exceptions.
No tests or build were rerun; the execution results above remain historical.
Those exceptions are not missing
shared-helper coverage and must not be replaced with stale fixed dates, fake
live JWT expiry or colliding persisted IDs just to check the parent box.
Accounts, Party and Products persistence-bound fact stamping also still uses
wall time; widening their handlers into a new clock architecture is outside
this bounded review. Further universal clock coverage would require separately
scoped production work, not another fabricated fixture test.
At this fixture-reconciliation stage, broader E9-S1 fast-rule and other-context
HTTP scope was still partial. Subsequent five-context HTTP evidence and Brad's
accepted E9-S1 scope close that disposition independently.

## Not proved

**Historical assessment before the later HTTP, login, recovery and scope
closures.** The current accepted disposition is recorded at the end of this
document; fixture-specific limitations below remain valid.

The domain-only runs above do not validate HTTP routing, Alba hosting or
authorization; the bounded HTTP validation below covers the real Accounts read
routes, their production authorization policies, and a synthetic authenticated
role/tenant matrix. Neither these isolated domain slices nor the bounded Alba
test validates JWTs; synthetic claims bypass token signature and lifetime
validation. Existing Aspire
`IdentityTokenTests` and `AccessPolicyTests` separately cover both-bank JWT
validation and endpoint authorization. The E11 validation record documents
their live evidence: two consecutive cold full-suite runs passed **102/102**,
including both realms' negative-token cases and the access matrix. The Aspire
tests use Keycloak-issued tokens for wrong-audience, expiry and tenant-claim
cases, plus a locally generated ephemeral RSA key for the unknown issuer; they
are infrastructure-backed integration tests, not deterministic offline JWT
fixtures. This supports only the E9-S1 JWT/endpoint sub-checkbox. The adjacent
E9-S1 browser-facing login/token-validation integration-test checkbox remains
open; the E11 record documents a manual browser flow, not an automated
regression test. Account recorded-time replay and Finance tenant projection
lag/rebuild are separately substantiated by the E4/E6 integration records
above; the statement test is not a parameterized as-of statement API or
historical recorded-time statement query. The broad fast-unit-test requirement
remains open. The shared deterministic fixture/data-builder and credential
safety contract is recorded below; it does not claim that every integration
test is wall-clock-independent. E9-S2 tracked retry/error-queue coverage and the E8
restart-recovery blocker are documented below and in their respective records.

## Shared fixture and credential-safety contract — 2026-10-31

The E9 test corpus now has a shared fixture/data-builder contract in
`tests/CoreBanking.Tests/SyntheticTestData.cs`:

- Offline domain fixtures use `demobank`, the fixed business date
  `2026-10-31`, and the fixed occurrence time `2026-10-31T12:00:00Z`.
- Purpose-scoped account/product/party and journal identities are derived from
  SHA-256 input names, so equivalent fixture construction and replay produce
  stable identities. The contract test checks this behavior and journal replay
  identity directly.
- Party names/documents carry explicit synthetic/demo labels. Shared Aspire
  probe resource names use fresh GUID suffixes instead; they must remain unique
  to avoid collisions in the serialized shared stores. Persisted replay tests
  continue to reuse the identity under test rather than generating a new one.
- `DemoIdentity.Load` accepts only `demobank` and `harborcu` and rejects other
  names before constructing a fixture path. The copied
  `realms/*-realm.json` fixtures are the only identity-credential inputs used
  by the tests; their imported disposable values are consumed in memory, not
  printed. Aspire-generated local connection strings are likewise not logged.

The audit covered all **53 C# files under `tests/`**, including both test
projects, for test-side wall-clock reads, environment/configuration access,
fixture file reads and generated identity use. No `.env` file reads or
production credential/service dependencies were found. The only direct
environment-variable read is the test-only `DemoFaults__Enabled` opt-in check.
`DemoIdentity` and `PartyRealmFixtureTests` read only the copied realm fixtures;
the Keycloak integration paths intentionally request short-lived local tokens
from the disposable realm. No repository-wide content scan of realm credential
values was performed or needed for this contract.

The contract is not a claim that the full suite is deterministic or
infrastructure-free. Wall time remains intentional for OIDC token-expiry
validation (`IdentityTokenTests`), the schedule/restart test that observes a
due recurrence, month-end capitalization against the current New York business
date, Finance period selection that avoids previously-used shared-store
periods, and recorded-time replay/recovery scenarios that must bracket actual
persisted event timestamps. Aspire lifecycle deadlines and bounded
database/projection/broker polling use wall time to prevent hangs; those are
waits, not business-effective dates. `ContractCompatibilityTests` now uses a
fixed occurrence time for its serialization fixtures. Other Aspire tests
continue to allocate unique GUID entity IDs where they write to shared tenant
stores. These exceptions are documented rather than replaced with stale fixed
dates or shared IDs.

Validation — **2026-10-31**:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~SyntheticTestDataContractTests|FullyQualifiedName~FinanceInvariantTests|FullyQualifiedName~ProductTermsInvariantTests|FullyQualifiedName~AccrualAndFinanceClockTests' --verbosity quiet
```

The focused selector passed **21/21** tests after the shared fixture changes.
The local equivalent of the full CI infrastructure-free selector passed
**90/90**, with no skips.
The test-project build completed; warnings were the repository's existing
NU1507 package-source warnings and Accruals nullable warnings. The CI fast
selector now includes `SyntheticTestDataContractTests`; the full Aspire suite
was not rerun here. `ContractCompatibilityTests` passed **33/33** after replacing
its incidental wall-clock timestamps. The initial unfiltered contract-test run
reported **63/64** because the ownership ledger omitted the month-end
`AccrualIdentity` and `PeriodCapitalizationIdentity` non-message helpers.
The 2026-10-31 follow-up explicitly allows those two types and requires that
they remain static, have no `MessageIdentityAttribute`, and do not implement
`IIntegrationMessageV1`. The ledger still compares every exported type with its
explicit message/value-object/helper inventory; unknown types are not filtered.

Resolved validation:

```sh
dotnet test tests/CoreBanking.Contracts.Tests/CoreBanking.Contracts.Tests.csproj --no-restore --verbosity quiet
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~SyntheticTestDataContractTests|FullyQualifiedName~FinanceInvariantTests|FullyQualifiedName~ProductTermsInvariantTests|FullyQualifiedName~AccrualAndFinanceClockTests|FullyQualifiedName~PartyRealmFixtureTests' --verbosity quiet
git diff --check
```

Full contracts: **64/64 passed**. Affected fast fixture/domain selectors:
**22/22 passed**. Both had zero failed/skipped tests. The contract project
compiled successfully; existing NU1507 package-source warnings remain.
No production types, AppHost resources, or credentials were changed.

## Authorization-code login regression — 2026-10-31

`BrowserFacingLoginTests.PublicAuthorizationCodeLoginValidatesCallbackAndApiToken`
now executes a real authorization-code login against the Aspire-hosted Keycloak
fixture for both `demobank` and `harborcu`:

- It reads each realm's live discovery document and requires its issuer,
  authorization endpoint, and token endpoint to use the exact browser-facing
  `http://localhost:18080` origin; container-internal hostnames cannot silently
  replace that public authority.
- A test-owned localhost callback listener on port `18084` receives the actual
  authorization response. The test checks the exact callback path, issuer and
  state, exchanges the single-use code using the original S256 PKCE verifier,
  and checks the ID-token nonce and both tokens' expected issuer/audience.
- It sends the access token to the production Accounts `/ping` endpoint, which
  validates the signature, issuer, audience and lifetime; the response must
  identify the same bank realm.
- Credentials, callback codes, verifiers and token contents remain in memory
  and are not printed or persisted. Test failures report only redacted status
  and route diagnostics.

This is an automated, headless protocol-level test of the browser-facing
Keycloak flow, not visual browser automation and not a test of a banking UI.
The test-owned cookie jar mirrors the browser's Secure-cookie exception for
loopback HTTP only at the fixed local Keycloak origin; no production security
setting is relaxed.
The APIs run as Aspire project processes; containerized API backchannel
configuration is not claimed. The existing E11 record separately documents
Keycloak's internal-host discovery check.

Build and live targeted run:

```sh
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity quiet
ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~BrowserFacingLoginTests' --verbosity minimal
```

Result: **2 passed, 0 failed, 0 skipped** (one successful code-flow login per
realm). Build completed with zero errors and the existing NU1507 package-source
warnings. Aspire disposed its owned resources; the fixed application/callback
ports were free and no Podman containers remained after the run. `git diff
--check` passed.

## Alba HTTP validation — 2026-10-29

### Authenticated follow-up — 2026-10-31

`AccountAuthorizationHttpTests` uses Alba **8.5.3** with the existing
Wolverine.HTTP **6.51.1** packages. The original three infrastructure-free
cases establish anonymous challenges and route discovery:

- Anonymous GETs on `/api/accounts/{id}` and
  `/api/tenants/demobank/accounts/{id}` return **401** and exactly one
  `WWW-Authenticate: Bearer` header. Each response must have the expected
  matched `RouteEndpoint` and production `AccountRead` authorization metadata.
- An unknown URL returns **404** without a `WWW-Authenticate` header, guarding against
  a blanket authorization/fallback response masquerading as endpoint coverage.

The 2026-10-31 follow-up adds thirteen cases through those same production
Wolverine.HTTP routes:

- All five production `AccountRead` roles (`customer`, `teller`,
  `customer-service`, `ops`, `auditor`) reach each route for a matching
  synthetic `demobank` identity. A test-owned Marten query-session proxy
  receives the production aggregate lookup and returns no account, so the
  expected response is **404**, not a fabricated success response.
- An unrelated role receives **403** on both routes, and a `demobank` identity
  requesting `/api/tenants/harborcu/accounts/{id}` receives **403**. Neither
  denied request resolves the query session or reaches the aggregate query.
- The original anonymous **401** challenge and unknown-route **404** assertions
  remain unchanged.

### Bootstrapping seam and safety boundary

Accounts `Program` eagerly requires all tenant database and broker configuration.
`AddAccountsPersistence` also registers startup schema application, resource
setup, the async daemon and Wolverine persistence. `Program` adds RabbitMQ
provisioning/listeners and realm readiness. None is needed for these isolated
authorization and missing-account checks, and none is run here.

Instead, `AlbaHost.For(WebApplicationBuilder, configureRoutes)` starts an
in-memory TestServer using only the two **actual production endpoint types**
discovered from their production assembly. No endpoint method/route clone is
introduced. The host calls production `AddBankAuthentication` against a
synthetic HTTPS `.invalid` issuer, then uses the same authorization middleware,
`RequireAuthorizeOnAll` and canonical tenant claim convention as Accounts.
Only requests carrying a test-only role header use a synthetic authentication
handler; it creates synthetic issuer/tenant/role claims and the canonical
tenant claim. Requests without that header retain production scheme selection,
so anonymous challenge assertions still use the real configured JWT bearer
scheme. The synthetic handler does **not** validate JWT signatures, expiry,
audience, or production startup/readiness. Wolverine runs in `MediatorOnly` mode
with message-handler discovery disabled and HTTP discovery restricted to those
two read endpoints.

`IQuerySession` is a test-owned proxy that supports only the production aggregate
read used by these endpoints and returns `null`; it has no database and cannot
persist writes. The denied-role and tenant-mismatch cases verify that this read
is not invoked. The JWT backchannel likewise throws rather than making
discovery/signing-key HTTP calls. Configuration sources are cleared, and the
host never registers database connections, broker transports, resource setup or
realm-readiness hosted services. The class uses its own shared xUnit fixture,
not `AspireCollection`. No AppHost, fixed port, external service, fixed wait,
schema operation or browser interaction is involved. Production code is unchanged.

### Exact validation

After adding the package references, the first targeted `dotnet test` restored
Alba successfully but found a missing HTTP extension-method import; it was
corrected before the successful runs.

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccountAuthorizationHttpTests' --verbosity quiet
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~AccountAuthorizationHttpTests' --verbosity quiet
git diff --check
```

Result: **3 passed, 0 failed, 0 skipped**. The build emits the existing **16 NU1507**
multiple-package-source warnings (`nuget.org`, `jasperfx`), with no compile errors
or other package warnings. The no-build repeat passes. `git diff --check` passes.

### Authenticated follow-up validation — 2026-10-31

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccountAuthorizationHttpTests' --verbosity quiet
git diff --check
```

Result: **16 passed, 0 failed, 0 skipped** (the three retained cases plus
thirteen authenticated/tenant cases). The focused test build completed without
compile errors; existing NU1507 package-source warnings remain. `git diff
--check` passes.

This proves isolated Alba hosting, Wolverine endpoint discovery, anonymous
challenges, role-based allow/deny decisions, tenant route mismatch denial, and
that valid-role reads invoke the actual endpoint's aggregate-read path. It does
**not** prove a successful persisted account response, Marten database behavior,
the production `Program` startup, JWT validation, browser login, realm
discovery, timestamp replay, projection lag/rebuild or restart recovery. The
parent Alba checklist item remains open for broader HTTP coverage. At the time
of this authorization validation, E9-S2 tracked retry/error-queue replay was
still open; see the later follow-up below.

## E9-S2 tracked-session feasibility — 2026-10-29

**Outcome at that time: blocked under the no-external-resources constraint.** No
tracked-session test had then been added, built or run. This dated feasibility
assessment is superseded by the two tracked-session follow-ups below.

### Production execution and storage prerequisites

- `CoreBanking.Accounts.Contracts.AccountOpened` is the integration contract.
  `AccountOpenedHandler.Before` and `Handle` validate tenant, publisher, human
  actor, authenticated service, party identity and immutable product terms.
  Execution requires `Envelope`, `BankTenantRegistry`, `IMessageContext` for
  `Before`, a tenant-specific Marten `IDocumentSession`, logging and cancellation.
- `Handle` calls
  `session.Events.AggregateStreamAsync<GLJournalTransaction>(message.AccountId)`.
  An existing stream returns `null`; otherwise it sets session audit metadata
  and returns `GLJournalPosting.StartStream(posted)`. That method validates the
  journal and returns `MartenOps.StartStream<GLJournalTransaction>` as an
  `IStartStream` persistence action. The account ID is both the journal stream
  identity and the opening fact's source event ID.
- The legitimate duplicate assertion therefore needs a committed first stream,
  a second delivery with a distinct envelope ID, and a fresh storage read proving
  exactly one journal event/stream and unchanged audit metadata. Tracking message
  completion alone does not establish that result.
- Finance `Persistence/MartenConfiguration.cs` registers PostgreSQL tenant
  databases, startup schema application, async projections and
  `IntegrateWithWolverine` with a Finance master connection.
  `Program.cs` applies `AutoApplyTransactions()` and configures Rabbit durable
  endpoints. A narrow test host could omit Rabbit, Keycloak, HTTP and projections,
  but it still needs real Marten/PostgreSQL for this handler's read and write.
  Keeping the production durable messaging setup also requires its Wolverine
  storage/resources; in-memory transport is not in-memory Marten persistence.

### Why the existing isolated-host seam is insufficient

`AccountAuthorizationHttpTests` legitimately uses an isolated Alba/Wolverine host
because anonymous authorization rejects requests **before** persistence.
Its throwing `IQuerySession` registration cannot support Finance handling.
Replacing `IDocumentSession`, the event-store aggregate lookup or the
`IStartStream` action with a dictionary/mock would replace the very persisted
duplicate guard and transaction behavior that this requirement needs to test.
Switching stores would require production API/architecture changes, not a bounded
test of the current Marten handler.

`FinanceJournalRecoveryTests.FinanceTestHarness` is already broker-free and uses
test-owned schemas, but obtains three real Finance database connections from
`AspireFixture`; it is not an infrastructure-free fixture. The existing
`BrokerDurabilityTests.DuplicateSourceEventWithDifferentEnvelopeIdsPostsExactlyOneFinanceJournal`
already verifies real broker duplicate handling and unchanged persisted events.
It is not a tracked-session test and was not duplicated here.

### Remaining work

When infrastructure execution is permitted, add a database-backed, test-owned
host discovering the actual `AccountOpenedHandler`, use Wolverine
`TrackActivity()` / `ExecuteAndWaitAsync` around distinct-envelope deliveries,
and verify committed stream state independently. Explicitly supply the trusted
post-ingress tenant/audit envelope context: a local delivery does not execute
`BankTenantEnvelopeMapper`, whose `authenticated_service_id` derives from the
Rabbit publisher's `UserId`. Such a test can cover the handler/storage flow,
not broker authentication, durable inbox/outbox, retry or error replay.

No AppHost, container, database, broker, Keycloak or browser was started,
stopped or contacted for this assessment. Only this record and the open plan
item were edited; `git diff --check` passed.

## E9-S2 tracked-session follow-up — 2026-10-31

The earlier feasibility assessment was limited to source inspection under a
no-external-resources constraint. With an owned Aspire test run permitted, two
tracked-session tests now cover the requested Accounts-to-Finance handler path
and duplicate source-event handling:

- `FinanceJournalRecoveryTests.AccountOpenedIsTrackedThroughTheFinanceHandlerAndPersisted`
  sends a valid `AccountOpened` through Wolverine's tracked session, asserts the
  sent, received and successful message records, then reads the committed
  Finance stream through a separate Marten session and checks its source ID and
  balanced journal lines.
- `FinanceJournalRecoveryTests.DuplicateSourceEventWithDistinctTrackedDeliveriesPersistsOneFinanceJournal`
  sends the same source event twice through separate tracked sessions, asserts
  both sent/received/succeeded records and distinct received envelope IDs, then
  verifies the original persisted event is unchanged and the stream still has
  exactly one event.

The test-owned host discovers the production `AccountOpenedHandler`, uses its
production validation and `MartenConfiguration`, enables Wolverine balanced
durability and durable local queues, and applies the normal Marten/Wolverine
transaction middleware. Aspire supplies the real Finance tenant databases;
each run uses its own Marten and Wolverine schemas. The local test host does not
connect to RabbitMQ, so it cannot collide with the Aspire Finance service's
broker queues. Instead, it supplies the explicitly synthetic, trusted
post-ingress tenant, issuer, publisher, service identity and actor metadata.
The production tenant/publisher/actor/source checks remain enabled, but this
does not validate RabbitMQ `UserId` authentication or the production
`BankTenantEnvelopeMapper`. The production Finance `Program` is not hosted
in-process by these two tests. Existing `BrokerDurabilityTests` remain the
separate evidence for actual RabbitMQ delivery, retry and error-queue replay.

Validation — **2026-10-31**:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore \
  --filter 'FullyQualifiedName~AccountOpenedIsTrackedThroughTheFinanceHandlerAndPersisted|FullyQualifiedName~DuplicateSourceEventWithDistinctTrackedDeliveriesPersistsOneFinanceJournal|FullyQualifiedName~BrokerDurabilityTests.DuplicateSourceEventWithDifferentEnvelopeIdsPostsExactlyOneFinanceJournal|FullyQualifiedName~FinanceInvariantTests' \
  --verbosity quiet
```

Result: **13 passed, 0 failed, 0 skipped** (two new tracked-session cases,
the existing RabbitMQ duplicate-delivery case, and ten Finance invariant
cases). The test build completed; the existing NU1507 multiple-package-source
warnings remain. A separate `FullyQualifiedName~FinanceJournalRecoveryTests`
run passed **6/6**, including the other existing recovery scenarios. Before
and after the owned run, Podman had no containers and
the fixed Aspire ports were free. Six pre-existing Finance service processes
on unrelated ephemeral ports remained unchanged; no DCP/AppHost process was
running. The Aspire fixture disposed its owned application.

This closes the tracked `AccountOpened` flow and duplicate-source-event
subtask. Retry and error-queue replay are recorded in the follow-up below.
These test-host scenarios do not claim end-to-end tracking across separate
Accounts and Finance processes; the broker durability tests remain separate
evidence for actual RabbitMQ delivery.

## E9-S2 tracked retry and error-queue replay — 2026-10-31

The existing `FinanceJournalRecoveryTests` harness now also exercises retry
and durable error-queue recovery around the production `AccountOpenedHandler`:

- `TrackedDurableAccountOpenedRetriesTransientPersistenceFailureThenCommitsOnce`
  injects two test-owned PostgreSQL event-insert failures in the harness's
  unique Marten schema. The production handler still validates the real
  envelope context and commits through the real Marten transaction after
  Wolverine retries. Tracking confirms the same sent/received envelope
  succeeds; the trigger records three insert attempts, the durable inbox
  acknowledges that exact ID, and a fresh Marten read finds exactly one
  balanced journal event and stream.
- `TrackedDurableAccountOpenedReplaysExhaustedErrorAfterRepairAndPersistsOnce`
  keeps the test-owned event-insert failure armed until the envelope exhausts
  its three configured retries. The tracked first delivery records
  `MovedToErrorQueue`, exactly four insert attempts, and no journal. The test
  loads the dead letter through Wolverine's durable API, checks its envelope ID,
  correlation/tenant/user metadata, and compares the serialized body hash and
  complete headers with the original tracked envelope. It drops only its own
  trigger, marks only that envelope replayable using the tenant's message store,
  and observes the replay in a separate tracked session. That session records
  the same envelope as received and `ExecutionFinished`; the durable inbox
  acknowledges it, the error record is gone, and an independent Marten read
  finds exactly one balanced journal event and stream.

The supported replay path is the tenant-specific store obtained from
`IWolverineRuntime.Stores.FindForTenantAsync(tenant).Single().DeadLetters`.
Calling `ReplayAsync` on the multi-tenant aggregate `Storage.DeadLetters`
surface throws `NotSupportedException`. In the replay tracking result,
`ExecutionFinished` was the observed successful completion record rather than
`MessageSucceeded`; the test asserts that observed record and independently
verifies the durable inbox and persisted journal.

The host retains the existing limitations: it simulates Accounts after trusted
ingress and uses durable local queues, but does not run RabbitMQ, the production
Finance `Program`, `BankTenantEnvelopeMapper`, or the Accounts process. It
proves handler validation, Marten persistence, local durability, retry and
durable replay; it does not prove Rabbit publisher authentication, production
cross-process outbox/inbox tracking, or broker-level retries. Existing
`BrokerDurabilityTests` separately cover those RabbitMQ durability paths.

New messages use a fixed synthetic occurrence timestamp and business date
(`2026-10-31`). The test-only fault trigger is removed by its owning helper, and
the harness drops only its unique Wolverine/Marten schemas.

Validation — **2026-10-31**:

```sh
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity quiet
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName~FinanceJournalRecoveryTests|FullyQualifiedName~BrokerDurabilityTests|FullyQualifiedName~FinanceInvariantTests' \
  --verbosity minimal
git diff --check
```

Result: build succeeded with **0 errors** and the existing 16 NU1507
multiple-package-source warnings. The combined tracked/recovery, broker
durability and Finance invariant selector passed **21/21**, with 0 skipped.
`git diff --check` passed. Before and after the owned Aspire run, Podman had no
containers, the fixed Aspire ports were free, and no DCP/AppHost process was
running; the fixture disposed its owned application.

## Production Accounts Alba and persistence — 2026-10-31

`AccountProductionHttpTests` adds **24** infrastructure-backed regressions in
the existing test project. Its shared class fixture calls
`AlbaHost.For<AccountsProgram>` against the actual Accounts entry point, rather
than constructing a replacement web application or restricting route discovery.
Accounts already has a public partial `Program`; the test project adds an
`AccountsApi` project-reference alias to distinguish that type from other
referenced entry points. No production source or dependency versions changed.

### Topology and isolation

The existing serialized `AspireFixture` starts its disposable local PostgreSQL,
RabbitMQ, Keycloak, CritterWatch shell and external service processes. The
in-process Accounts host gets the fixture's Accounts master/tenant connections
and provisioned service connection through a host-local Alba configuration
override. All connection strings and tokens stay in memory.

The test configures a unique `e9_http_<random-id>` schema for Marten and
Wolverine message storage in `accounts-master`, `accounts-demobank` and
`accounts-harborcu`. Production startup applies those resources and starts the
Accounts async projection daemon. The test checks the schema and durable inbox
table in all three databases. It does not reset, drop or seed the external
services' `public` schemas.

`DisableAllExternalWolverineTransports()` prevents the in-process host from
competing with Aspire's Accounts process for any production Rabbit consumer;
`RunWolverineInSoloMode()` avoids clustered node coordination on that host.
Production Rabbit configuration is still executed, but broker connections,
delivery, consumer authentication, outbox delivery and clustered durability are
**not** validated by this Alba slice. Existing broker tests remain separate.

The application uses its existing Development configuration for the
disposable HTTP issuer. The test does not replace any authentication scheme,
token validator, authorization policy, realm readiness service, session,
endpoint or response. It leaves issuer/audience/signature/lifetime validation
enabled and obtains actual fixture JWTs through `IdentityProbe`/`DemoIdentity`.
`BankRealmReadiness` really reaches both discovery documents during startup.

The process entry assembly is the test runner. Explicitly setting Wolverine's
supported `ApplicationAssembly` property to the Accounts assembly is therefore
necessary for production endpoint discovery. An initial runtime probe exposed
missing Accounts routes without that override; the corrected fixture discovers
the complete Accounts assembly and passes the production route/startup checks.
No selective route-copy or fake read response remains in the new suite.

### Persisted setup and assertions

Fixture setup appends the actual domain `CoreBanking.Accounts.Api.AccountOpened`
event through tenant-specific `Host.DocumentStore().LightweightSession(...)`
sessions and commits it to PostgreSQL. It does not perform the successful
account-opening HTTP/product/party workflow or publish an integration fact.
Fixed synthetic timestamps, business dates, account/product identities and
amounts come from the shared helper; customer party IDs come from the signed
disposable realm fixture tokens.

Both bank databases deliberately contain the same account ID with different
amounts, currencies, terms and owner parties. A second account belongs to a
different party; another account exists only in DemoBank. Tests verify:

- Full production startup, live realm readiness registration, real Marten and
  Wolverine schema setup, both production write/read route registrations,
  anonymous health `200` and protected ping `401`.
- Both scoped and unscoped account reads return `200` for all five allowed roles
  in both realms. Assertions check account ID, amount, currency, status, business
  date, every product-term field, and the validated canonical tenant claim.
  Independent Marten sessions verify the committed source event and aggregate.
- Unknown IDs return genuine persisted `404` and have no stream. HarborCU
  cannot read the DemoBank-only account through either route.
- Anonymous requests and tokens with a tampered signature return `401`;
  anonymous challenges carry `WWW-Authenticate: Bearer`. An unknown route
  remains `404`, not an authorization challenge.
- Valid service tokens lacking an account-read role return `403`; foreign-bank
  and unprovisioned tenant paths return `403` in both directions.
- Customer tokens get `404` for another party's account while teller tokens
  read it successfully, on both routes. The positive role matrix separately
  proves each customer can read its own account.
- Both production write paths return anonymous `401`, customer `403`, and
  teller `400` with the expected opening-amount validation error. The tenant's
  event count remains exactly its seeded count.

### Verified result and cleanup

Actual evidence date: **2026-10-31**. Final affected-selector run:

```sh
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity quiet
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName~AccountProductionHttpTests|FullyQualifiedName~AccountAuthorizationHttpTests|FullyQualifiedName~PlatformSmokeTests' \
  --verbosity normal
git diff --check
```

Build: **0 errors**, with the existing **16 NU1507** multiple-source warnings.
Tests: **45/45 passed**, **0 skipped**, about **38 seconds** total: 24 new
production-host cases, 16 preserved synthetic authorization cases and 5
platform smoke cases. The preceding production/synthetic combined selector also
passed **38/38** before the two write-validation cases were added.

The class fixture disposes Alba/Marten before dropping only its three owned
schemas and querying their absence. Aspire then disposes its application.
Before/after the run, the fixed `18080–18087` and `15888` listeners were absent;
Podman listed no containers or volumes. No shared resource reset or manual
process kill was used. Final process inventory found six orphaned Finance
processes (PIDs `50153`, `51499`, `51994`, `52928`, `53347`, `53811`) started
between 15:04 and 15:15, before this task began at 16:45. They use other local
ports and were left untouched because this fixture does not own them. No
newly started service or DCP/AppHost process remained from these runs.
Host-local logging is disabled and HTTP assertions
avoid bearer-header/response-payload dumps. Whitespace checks passed.

This completes the **bounded Accounts** broader-Alba task, not all E9-S1
acceptance: other contexts' Alba HTTP coverage and persistence-bound command
guards are not established here. CI's existing unfiltered infrastructure stage
already selects this class; the fast selector is intentionally unchanged.
The next verification is the coordinator's final integrated regression across
the full existing suite.

## Accumulated regression verification — 2026-10-31

Validation report completed at **2026-10-31 18:15:40 EDT**:

- `dotnet build CoreBanking.slnx --configuration Release --no-restore
  --verbosity minimal` succeeded. The existing multiple-package-source
  `NU1507` warnings were present; no source changes were made during this
  verification.
- The complete `CoreBanking.Contracts.Tests` suite passed **64/64**, with
  **0 failed, 0 skipped**.
- The CI fast `CoreBanking.Tests` selector passed **117/117**, with
  **0 failed, 0 skipped**. This includes the new pure Accruals calculation
  cases.
- The new `MonthEndCapitalizationTests` integration scenario passed **1/1**
  in **17 seconds**, including the multi-currency receipts, replay, Finance
  close and current trial-balance assertions.
- The unfiltered `CoreBanking.Tests` regression did **not** complete. A first
  run was stopped after 30 minutes without a test report. A second run with
  VSTest hang diagnostics was stopped after 40 minutes; no completed TRX was
  written. Discovery listed **341** test cases. The running output exposed
  `ServiceProvenanceTests.InvalidBrokerProvenanceIsQuarantinedWithoutStateOrOutboxWrites`
  for `demobank` / `forged-header-user-id` as failed at 1:52. A focused
  reproduction failed **1/1** in **26 seconds**.

The focused failure is a test-observation race, not a change in the accrual
implementation: after the test's valid account-open setup, its before-snapshot
waits for outgoing envelopes and the Accounts balance projection, but not the
independent Finance trial-balance projection. That Finance read-model table is
empty in the baseline snapshot and gains a row before the after-snapshot,
causing the all-table equality assertion to fail. The case is outside this
change set and was not modified. The unfiltered suite's final pass/fail/skip
counts remain unknown; do not treat it as passing or complete.

Before each owned Aspire run the fixed ports `18080–18087` and `15888` were
clear, and Podman had no containers or volumes. The six pre-existing Finance
processes on unrelated ports were left untouched. After the interrupted run,
its test-owned DCP process was stopped by exact PID; Podman had no remaining
containers or volumes, and the fixed listeners were clear. No volume reset,
purge or manual volume deletion was performed. `git diff --check` passed.

## Bounded suite diagnosis — 2026-10-31

Follow-up report completed **2026-10-31 18:39 EDT**. No second unfiltered
341-case run was started. `dotnet test --list-tests` discovered **341 cases
across 44 test classes**. Bounded Release selectors were used to exercise the
suspected lifecycle classes, largest classes, and remaining broker, tenant,
identity and persistence groups. Each completed in **50 seconds to 3 minutes
7 seconds**, with no selector timeout or stalled active test. These are
separate fixture runs with overlap, not a substitute for one complete
unfiltered result:

| Selector group | Result | Elapsed |
| --- | ---: | ---: |
| Restart, schema-reapplication and platform lifecycle | 8/8 passed | 1m32s |
| Party profiles | 39/39 passed | 1m02s |
| Accrual, finance, schedule, broker and account workflows | 39/40 passed | 2m57s |
| Account HTTP, token and authorization | 72/74 passed | 2m18s |
| Party onboarding, tenant isolation, product and account transactions | 54/54 passed | 3m07s |
| Access policy alone | 12/12 passed | 1m32s |
| Broker provenance and service identity | 24/24 passed | 1m30s |
| Service provenance alone | 21/21 passed | 2m00s |
| HTTP idempotency | 3/3 passed | 50s |
| Month-end scenario (previous focused result) | 1/1 passed | 17s |

Two independent blockers were reproduced in the combined selectors; neither
is a stalled case:

- `AccrualBatchTests.DevelopmentFaultDemoRetriesEodAndAccrualWithoutDuplicatingAccountOrLedgerEffects`
  failed immediately because its fault-inspection request received **404**
  instead of **200**. The AppHost propagates `DemoFaults__Enabled` only when
  `DemoFaults:Enabled` is explicitly configured; the test invocation did not
  opt in. The separate `DevelopmentFaultRoutesRequireTheExplicitOptIn` case
  passed. The full-suite failure remains unresolved.
- Two `AccessPolicyTests.BankRolesEnforceOwnershipReadOnlyLimitsAndCrossBankDenial`
  cases failed only in the combined account/auth selector: the whole-database
  Finance trial-balance snapshot changed by **23** in `synthetic-cash`
  (USD 19→42 for DemoBank; CAD 206→229 for HarborCU). The same class passed
  **12/12** alone. Its negative-operation snapshot waits for outboxes and
  Accounts projections, but not the independent Finance trial-balance
  projection; each role case also creates accounts before comparing the
  global snapshot. This is consistent with shared fixture data/projection
  advancement, not a demonstrated unauthorized write.

At this diagnosis stage, the previously recorded `ServiceProvenanceTests`
snapshot race had not yet been changed. Its earlier focused `demobank` /
`forged-header-user-id` reproduction failed, but the full class passed **21/21**
in its own bounded run. `AccessPolicyTests` also passing alone and failing
after neighboring account cases is further evidence that whole-store snapshot
assertions are sensitive to state and projection timing across the shared
Aspire fixture. It does not identify the test that prevented the earlier
unfiltered invocation from completing.

The restart/schema/platform selector, which includes
`FinanceServiceRestartTests.PendingFinanceInboxSurvivesServiceRestartWithoutDuplicateAccountOrJournal`,
completed all **8/8** tests in 1m32s. It did not hang in startup, restart, or
fixture teardown. After that run, one extra Release Finance process was still
listening on an ephemeral localhost port; it started during the selector
window, but its PID did not match either PID reported by the restart test.
Ownership therefore could not be established safely, and it was left running.
It did not use ports `18080–18087` or `15888`. At report time there was no DCP,
no Podman container or volume, and no listener on those fixed ports. The six
pre-existing Finance processes recorded above were not touched.

**Diagnosis boundary at the time:** no individual class or lifecycle test
reproduced the 30–40 minute stall, and the stopped full runs left no completed
TRX or blame-sequence report from which to identify the final active case. The
strongest verified causes were the two test failures above and snapshot
sensitivity to shared Aspire state; neither proves the cause of the missing
full-suite completion. At that point the full regression remained
**unverified**, with final pass/fail/skip counts unknown. No source test had yet
been changed, no full suite had been repeated, and no commit had been made.
The follow-up implementation and regression results are recorded below.

## Test hardening and regression rerun — 2026-10-31

The test configuration now opts in to development fault routes only for the
dedicated `AccrualBatchTests` Aspire collection by passing
`DemoFaults:Enabled=true` to that test AppHost. Its fixture remains serialized
with the default Aspire collection because they use fixed local ports. All
other test AppHosts retain the default-off setting; the independent
`DevelopmentFaultRouteTests` verifies both fault routes return **404** without
the explicit opt-in.

`IdentityProbe` now settles the Finance trial-balance read model for both banks
before taking the baseline whole-store snapshot used by
`AssertDeniedWithoutWritesAsync`. It waits for the authorized Finance API to
report the correct tenant, `isCurrent=true`, and
`projectionPosition >= projectionTargetPosition`, after draining outboxes and
waiting for Accounts balance projections. The post-operation snapshot still
compares the complete captured store state without waiting or filtering rows,
so a delayed pre-existing Finance projection cannot be misreported as a write
from the rejected operation.

The Accounts projection-readiness check applies only to streams containing an
`account_opened` event. The account-reference allocator has its own stream and
is intentionally excluded because it has no account-balance read model.

The Release test-project build completed with **0 errors** and **18 warnings**
(including the existing `NU1507` package-source warnings):

```sh
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-restore --verbosity quiet \
  -consoleloggerparameters:ErrorsOnly
```

The affected integration selector, including `AccessPolicyTests`,
`ServiceProvenanceTests`, neighboring account/authentication classes and the
default-off route regression, passed **78/78**, **0 failed**, **0 skipped**, in
**3m24s**. The breakdown was `AccessPolicyTests` 12/12,
`ServiceProvenanceTests` 21/21, `AccountProductionHttpTests` 24/24,
`AccountTransactionTests` 10/10, `IdentityTokenTests` 10/10, and
`DevelopmentFaultRouteTests` 1/1. This includes both projection-sensitive
classes with neighboring account writes in the same fixture run. `AccrualBatchTests`
ran with its explicitly enabled test fixture and passed **2/2**, **0 failed**,
**0 skipped**, in **24s**.

The affected-selector command was:

```sh
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~AccessPolicyTests|FullyQualifiedName~ServiceProvenanceTests|FullyQualifiedName~IdentityTokenTests|FullyQualifiedName~AccountTransactionTests|FullyQualifiedName~AccountProductionHttpTests|FullyQualifiedName~DevelopmentFaultRouteTests' \
  --logger 'trx;LogFileName=e9-affected.trx' \
  --results-directory tests/CoreBanking.Tests/TestResults/e9-affected \
  --verbosity quiet
```

The explicit-opt-in selector was:

```sh
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~AccrualBatchTests' \
  --logger 'trx;LogFileName=e9-demo-faults.trx' \
  --results-directory tests/CoreBanking.Tests/TestResults/e9-demo-faults \
  --verbosity quiet
```

The first selector retained a completed TRX report at
`tests/CoreBanking.Tests/TestResults/e9-affected/e9-affected.trx`; the second
at `tests/CoreBanking.Tests/TestResults/e9-demo-faults/e9-demo-faults.trx`.

One full Release run was started at approximately **18:52 EDT** with detailed
per-test console progress, a TRX logger, and VSTest blame/hang diagnostics
(10-minute per-test hang limit, no dump). The owned command was stopped at the
20-minute bound (**20m04s** at the process check before stopping); it had not
produced a completed TRX or blame sequence. Review of the retained console
capture below establishes completed cases and HTTP timeout failures, but not
the precise test active when the stop signal was delivered. The final
pass/fail/skip counts remain unknown and the unfiltered suite is still
**unverified**. The test-owned DCP
processes and containers exited after stopping; ports `18080–18087` and `15888`
were clear, Podman had no running containers or volumes, and the known
pre-existing Finance/Aspire processes were left untouched. An unmatched
Release Finance process remained on an ephemeral localhost port; its ownership
could not be established safely, so it was also left untouched.

The full-run command used the following results path; the run produced no files
there before it was stopped, and its empty directory was removed:

```sh
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --logger 'console;verbosity=detailed' \
  --logger 'trx;LogFileName=e9-full.trx' \
  --results-directory tests/CoreBanking.Tests/TestResults/e9-full \
  --blame-hang --blame-hang-timeout 10m --blame-hang-dump-type none \
  --verbosity quiet
```

### Retained full-run diagnostic review — 2026-10-31

The command above is the exact full-run command (no credentials occur in its
arguments). Tool session `1016` retained its console output at:

```text
/var/folders/b9/yh7rl3952tz64mlbvh3krsw80000gn/T/1793487124771-copilot-tool-output-66429-3fa546fa-f153-4fad-a20b-43562110f3ea.txt
```

This is a tool-managed capture, not a repository-owned progress file, and it
was not examined adequately in the initial report. It contains **198 `Passed`
result lines and 9 `Failed` result lines**, not final suite counts. The adapter
reported assembly `Starting` at 0.35 seconds; there are no per-test `Started` /
`Finished` event pairs and no assembly `Finished` record. Completed-test
progress collection worked, but start-event collection was not configured, so
the last active case cannot be reconstructed merely from the last result.

The capture proves the default Aspire topology got beyond startup: Party
profile, audit and identity cases passed; all 21 `ServiceProvenanceTests`
passed. The Finance restart case passed, reporting **PID 18245 → 19184** and
successful duplicate/subsequent account processing. The eight isolated
`FinanceJournalRecoveryTests` cases then passed. The first subsequent failure
at **6m11s** was
`AccessPolicyTests.BankRolesEnforceOwnershipReadOnlyLimitsAndCrossBankDenial`
(`demobank`, `auditor`). All nine failures are **100-second HttpClient
timeouts** at `IdentityProbe.cs:135` (`Finance.SendAsync` for the
trial-balance baseline), with the same snapshot stack, approximately every
1m45s. The last captured failure is (`harborcu`, `ops`) at **20m08s**.
The elapsed discrepancy from the pre-stop process check reflects activity
between that check and signal delivery; no completed report was finalized.
This is evidence of continuing failing test execution, not startup failure
or a single silent 20-minute test hang. There is no fixture-teardown marker
before the stop.

The owned command tree stayed alive as wrapper `18119`, dotnet/test runner
processes `18120–18122`, and test executable **18127**. Owned DCP processes
`18136/18137` and three containers also remained during execution. After stop,
the runner exited and DCP/containers subsequently exited. The additional
orphan Finance process `18247` was not either PID reported by the restart
case; it remained untouched on port 17758 because ownership was not proved.

No hang collector timeout or sequence output appeared. VSTest's 10-minute
inactivity deadline is reset by test events; observed failures roughly every
105 seconds explain why it did not fire. An external stop before reporter
finalization explains the missing completed TRX; a blame sequence is not
guaranteed for an externally terminated run. Its absence is not evidence that
no tests executed.

**Next bounded diagnostic approach at the time of this review:** run the restart,
isolated Finance recovery, and a single failing AccessPolicy case in that
explicit order in one fixture; capture case-start/case-finish and fixture
phase records to a repository-owned progress log with flushes. Check Finance
`/health` and authenticated trial-balance HTTP immediately after restart and
after each isolated harness disposal; record Aspire resource PID and endpoint
mapping, and only owned Finance stacks if the endpoint stops responding.
The leading hypothesis is stale proxy/endpoint mapping after restart or
interference from the isolated Finance harness lifecycle; the existing
evidence does not yet distinguish them. Do not retry the whole suite blindly
or lengthen timeouts as a fix.
The later lifecycle follow-ups below document the bounded attempts and what
they did and did not establish.

The default fixture now passes **`DemoFaults:Enabled=false` explicitly**, and
the opted-in fixture passes `true`. A builder assertion verifies the effective
AppHost configuration (command-line configuration takes precedence over
ambient environment configuration). Both test-owned Finance and Accruals
resource environments also explicitly receive that same setting, avoiding
ambient inheritance independently of AppHost configuration. The default-off
HTTP test now passes the existing xUnit cancellation token to both requests.

After that review, only these two targeted configuration checks were run;
**no new full suite or restart/recovery reproduction was started**:

```sh
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
DemoFaults__Enabled=true \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~DevelopmentFaultRouteTests' \
  --logger 'console;verbosity=normal' \
  --logger 'trx;LogFileName=default-off-ambient-true.trx' \
  --results-directory tests/CoreBanking.Tests/TestResults/e9-fault-configuration \
  --verbosity quiet

PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
DemoFaults__Enabled=false \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~DevelopmentFaultDemoRetriesEodAndAccrualWithoutDuplicatingAccountOrLedgerEffects' \
  --logger 'console;verbosity=normal' \
  --logger 'trx;LogFileName=opt-in-ambient-false.trx' \
  --results-directory tests/CoreBanking.Tests/TestResults/e9-fault-configuration \
  --verbosity quiet
```

Default-off with inherited `true`: **1/1 passed**, **0 failed**, **0 skipped**,
**32.80s total runner time**. Dedicated opt-in with inherited `false`:
**1/1 passed**, **0 failed**, **0 skipped**, **41.28s total runner time**.
Both produced completed TRX files at the paths above and assembly
`Starting`/`Finished` markers. The preceding Release test-project build
succeeded with **0 errors**, **16 NU1507 warnings**. These checks verify
AppHost configuration precedence and the resulting child HTTP route behavior
under conflicting ambient values, not the unresolved post-restart HTTP
timeout.

Final targeted-run cleanup: no test executable or DCP remained, fixed ports
`18080–18087` / `15888` were clear, and Podman listed no containers or volumes.
The previously inventoried Finance/Aspire processes, including unmatched PID
18247, were untouched. No commit, push, shared-resource reset, or `.squad`
state write was performed. `git diff --check` passed.

### Post-restart HTTP lifecycle follow-up — 2026-10-31

A temporary ordered diagnostic ran the Finance restart case, all eight
`FinanceJournalRecoveryTests` cases, then the previously failing
`AccessPolicyTests.BankRolesEnforceOwnershipReadOnlyLimitsAndCrossBankDenial`
for `demobank` / `auditor`, all in one Aspire fixture. It completed **1/1**
with no failures. The restart replaced Finance PID **27733 → 27818** while the
fixture client and refreshed Aspire client continued to use
`http://localhost:18082/`. DCP PID **27627** owned the fixed `18082` listener;
the Finance child PID exposed no separate TCP listener in the process-scoped
`lsof` check, so a direct service-port comparison was not available. Both
clients returned health `200` and authenticated trial-balance `200` after
restart and after every isolated harness disposal. The first post-restart
trial-balance response was current only after catch-up (`projection=1`,
`target=2` initially; `2/2` after the first recovery harness); it ultimately
remained current through the auditor case (`4/4`). This ordered chain alone
did not reproduce the timeout.

The bounded combined selector
`FinanceServiceRestartTests|FinanceJournalRecoveryTests|AccessPolicyTests|ServiceProvenanceTests`
did reproduce the failure: **29/42 passed, 13 failed**. The first 20-second
bounded run and a repeated run after trying awaited isolated-host disposal had
the same result. In the retained TRX timeline, the restart passed at 19:47:51;
`TrackedDurableAccountOpenedRetriesTransientPersistenceFailureThenCommitsOnce`
then failed its post-harness-disposal Finance `/health` probe (19:48:36–19:48:58).
All 12 subsequent AccessPolicy cases failed their baseline authenticated
trial-balance request to the same fixed Aspire endpoint. The remaining
Finance-recovery and all ServiceProvenance cases passed. This localizes the
failure to the shared Finance HTTP path after the isolated recovery test in the
expanded sequence, not to restart endpoint rebinding alone. Replacing the
harness's synchronous `IHost.Dispose()` with awaited async disposal did not
change the result and was reverted; no production code was changed. The
available environment had no `dotnet-stack`, `dotnet-dump`, or `dotnet-trace`,
so no process stack was captured.

`IdentityProbe` now bounds these HTTP requests to **20 seconds** while keeping
the existing 90-second projection-freshness condition and all tenant/current
assertions. The restart test and transient-retry harness test also assert
Finance health plus authenticated, current trial-balance HTTP after their
respective lifecycle transitions. The 42-case selector still fails as noted
above; the full suite was not rerun. Root cause remains unresolved, so this is
diagnostic/regression coverage, not a claim that the suite is green. Test-owned
resources were disposed; after both runs, Podman had no containers and fixed
ports `18080–18087` / `15888` were clear. PID **18247** and all pre-existing
Finance/Aspire processes were left untouched. No `.squad` state, commit, push,
or shared-resource reset was performed.

### Paired Finance lifecycle snapshot — 2026-10-31

After the earlier first-failure run, one bounded run of the same 42-case
selector added fresh Aspire HTTP/resource/PID samples immediately after
restart, before isolated-harness creation, before isolated-harness disposal,
and after disposal. The complete TRX is retained outside the repository in
the Copilot session artifact
`e9-paired-lifecycle/e9-paired-lifecycle.trx`. It completed in **3m37s**:
**29 passed, 1 failed, 12 skipped**. The 12 skips were diagnostic fail-fast
skips after the first failure; they are not passing results. The first failure
remained
`FinanceJournalRecoveryTests.TrackedDurableAccountOpenedRetriesTransientPersistenceFailureThenCommitsOnce`.

The immediate post-restart sample recorded Finance **Running**, PID **66468**,
process alive since **22:13:30.683881 -04:00**, and fresh health **200**.
Before the failing isolated harness was created, the sample already recorded
Finance **Finished**, the same PID, and fresh health **TaskCanceledException**.
`Process.GetProcessById(66468)` was no longer able to open the process
(`ArgumentException`); therefore its actual exit time and exit code were not
available. Before-disposal and after-disposal samples both remained
**Finished** with fresh health requests canceled. The test's normal fixture
client then failed its bounded 20-second `/health` request. These paired
observations show that the failing test's own harness disposal did not mark
the Finance transition: the child was already gone before that harness was
created.

The transition occurred after the successful post-restart sample and before
the failing harness creation. A `TrackedDurableAccountOpenedReplaysExhaustedErrorAfterRepairAndPersistsOnce`
case completed in that interval, but this ordering does not prove that its
isolated-host disposal caused the exit. Inspection of the restart test shows
it kills only the original Finance PID, explicitly starts and waits for the
replacement, then rolls back its test-owned database lock; it does not
explicitly stop the replacement. No process exit time/code, child logs, or
causal trigger was available. Root cause therefore remains **unproven**.

The fail-fast skip and paired snapshot code have been removed. The permanent
20-second Finance HTTP bound and post-restart/post-harness HTTP recovery
assertions remain; no production behavior was changed. This run does not
justify another selector or full-suite run. The next decision is whether to
authorize a narrower trace at the interval after the restart test—especially
the preceding exhausted-replay harness disposal—before conducting any further
test run. The test-owned DCP listener, containers and runner were cleaned up;
pre-existing/uncertain processes were left untouched. No `.squad` state,
commit, or push was made.

### Finance exit trace follow-up — 2026-11-01

The authorized bounded expanded selector
`FinanceServiceRestartTests|FinanceJournalRecoveryTests|AccessPolicyTests|ServiceProvenanceTests`
completed in **7m54s** with **29 passed, 13 failed, 0 skipped** and a completed
TRX. Twelve failures were AccessPolicy Finance HTTP timeouts; the other was the
tracked transient-retry test's post-harness Finance HTTP probe. This was the
same failing class of reproduction, not a full-suite result.

Typed Aspire resource notifications, the Finance resource log stream, the
resource snapshot's PID/state/timestamps/exit code, and an OS `Process.Exited`
watch attached to the Aspire-owned child were captured. The replacement
Finance PID **22934** was `Running` after the restart. In the following
`TrackedDurableAccountOpenedReplaysExhaustedErrorAfterRepairAndPersistsOnce`
case, storage repair was recorded at **2026-11-01T06:34:11.127934Z**. The
replacement process's Aspire stop timestamp was
**2026-11-01T06:34:19.441821Z** and the resource changed to **Finished** with
**exit code 134**. This was before replay completed at
**2026-11-01T06:34:32.300928Z** and before harness disposal began at
**2026-11-01T06:34:32.319240Z**. The isolated harness therefore did not cause
this observed exit during disposal; the process ended while the replay case was
still running. The OS exit callback could not read `Process.ExitCode`, but the
Aspire snapshot supplied the exit code and stop timestamp.

Two subsequent targeted Finance-only runs reproduced the same transition while
executing the restart/replay sequence: replacement PIDs **25300** and **26039**
both ended with Aspire exit code **134** during the exhausted-error replay.
Both selectors completed **9/9, 0 failed, 0 skipped**; in the first, the later
bounded Finance HTTP recovery probe also passed. Thus this exit is correlated
with the replay interval, but it does not by itself prove the cause of the
expanded selector's HTTP timeouts.

The root cause remains **unknown**, and no production or test-behavior fix is
justified. Aspire's live Finance log watch produced no classifiable
Kestrel/ApplicationLifetime/error entries; its completed-resource log
snapshot contained **0 lines**, so there was no child exception or shutdown
reason to correlate with exit 134. The code only establishes the exact
resource transition and its timing, not why the child terminated. Instrumented
test code was removed. The exit traces and completed TRX reports remain in
Copilot session files; protected ports were clear and no Podman containers
remained after each run. Pre-existing Finance/Aspire processes were untouched,
and no commit, push or `.squad` state edit was made. Do not retry the full suite
or change production behavior until a diagnostic source can expose the Finance
child's terminating stderr/application-lifetime reason.

### Finance terminating exception and process-tree correction — 2026-11-01

The terminating cause is now **verified**, rather than inferred from exit 134:
the replacement Finance executable failed Kestrel startup because the original
Finance executable still owned its assigned backend HTTP port. Aspire's
`executable.pid` identifies the **`dotnet run` launcher**, not its service
subprocess in this pinned 13.6.1 launch mode. The restart test killed only that
launcher, orphaning the actual Finance service. An HTTP 200 could therefore come
from the original process even while Aspire reported the replacement Running.

Evidence was captured before the fault scenario using a temporary
`AppDomain.UnhandledException` observer installed before Finance host creation.
Its startup marker identified actual service PID **13833**, initially parented
by launcher **13829**; a bounded `/health` request returned 200. After restart,
the replacement executable PID **13913** recorded `terminating=True` at
**2026-11-01T13:34:11.652723Z**, with this exception chain:

```text
System.IO.IOException: Failed to bind to address http://127.0.0.1:14355: address already in use.
Microsoft.AspNetCore.Connections.AddressInUseException: Address already in use
System.Net.Sockets.SocketException: Address already in use
```

The captured frames passed through Kestrel `AddressBinder.BindEndpointAsync`,
`KestrelServerImpl.StartAsync`, `GenericWebHostService.StartAsync`,
`Host.StartAsync`, and the Finance entry point's `app.Run()`. A simultaneous
`lsof` check showed original executable **13833**, now parented by PID 1,
still listening on **14355**. Earlier targeted macOS DiagnosticReports confirm
the replacement *subprocesses*, not the Aspire launcher PIDs, received SIGABRT
(for example launcher 22934 versus report PID 22941); their native frames
include `DispatchManagedException`, `IL_Throw`, and `RunMain`. The reports alone
did not identify the managed exception. No memory dump or environment/argument
dump was collected. The empty Aspire resource-log API was not rerun.

The diagnostic selector completed **9 passed, 0 failed, 0 skipped** in
**1m22s** (TRX start/finish), again demonstrating that its previous assertions
could pass with a dead replacement. Exception/startup evidence and sanitized
runner output are retained only in Copilot session files. The temporary
observer and environment setting were removed before fix validation.

The correction is test-only: kill the fixture-owned Finance launcher's
**entire process tree**, retaining the same database, pending-envelope, replay,
duplicate-effect, authenticated HTTP, and projection assertions. The bounded
Finance HTTP recovery helper now also checks the Aspire resource's Running
state and live launcher before and after HTTP/projection checks, preventing an
orphan's HTTP response from masking replacement failure. The exhausted-error
replay case invokes this guard too. No production behavior was changed.

Fix validation used the existing Release runner with Podman and no restore:

```sh
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj -c Release --no-restore \
  --filter 'FullyQualifiedName~FinanceServiceRestartTests|FullyQualifiedName~FinanceJournalRecoveryTests' \
  --logger 'trx;LogFileName=finance-tree-fixed.trx' \
  --results-directory /Users/brad/.copilot/session-state/19e8e273-ae9a-413a-a32f-53b71d173615/files
```

This rebuilt the changed tests and restored production entry point, then
completed **9 passed, 0 failed, 0 skipped** in **2m33s**, with a finalized TRX.
Original launcher/service PIDs **14508/14510** were gone after the restart;
the replacement service **14613** was parented by replacement launcher **14611**.
All four were gone after fixture disposal. The diagnostic run's independently
verified orphan **13833** was explicitly stopped by exact PID; no pre-existing
Finance processes were stopped. Protected ports were clear and Podman had no
remaining containers before expanded validation.

The expanded regression command was:

```sh
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj -c Release --no-build --no-restore \
  --filter 'FullyQualifiedName~FinanceServiceRestartTests|FullyQualifiedName~FinanceJournalRecoveryTests|FullyQualifiedName~AccessPolicyTests|FullyQualifiedName~ServiceProvenanceTests' \
  --logger 'trx;LogFileName=finance-expanded-fixed.trx' \
  --results-directory /Users/brad/.copilot/session-state/19e8e273-ae9a-413a-a32f-53b71d173615/files
```

It completed **42 passed, 0 failed, 0 skipped** in **5m15s** (TRX
**08:38:00–08:43:15 -05:00**), with a finalized report and no diagnostic
exclusions. Original launcher/service **15403/15405** were gone after the
restart; replacement launcher/service **15896/15898** remained paired, and
the actual replacement owned its backend listener while `/health` returned
200 during validation. All four were gone after fixture disposal. Final
protected-port inventory was empty and `podman ps` reported no containers.
No `.squad` state edits, dependency installation, commit, push, or artifact
registration occurred; pre-existing dirty state files and unrelated processes
were preserved. `git diff --check` passed.

At this point the restart/replay/authorization/provenance blocker was resolved
by the process-tree correction, but the unfiltered 341-case regression remained
open. The subsequent completed full-suite result is recorded below.

### Final unfiltered Release regression — 2026-11-01

The Release solution build succeeded with the existing `NU1507` multiple-package-
source warnings and no restore. The complete contract suite passed **64/64**,
with **0 failed, 0 skipped**. The final unfiltered `CoreBanking.Tests` run
completed **341 passed, 0 failed, 0 skipped** in **14m05s**
(TRX test interval **09:42:00–09:56:05 -05:00**). The finalized report is
`TestResults/aspire-final-3/aspire-final-3.trx`; the report contains all 341
results and has no filter or test exclusions. A focused rerun of
`MonthEndCapitalizationTests` passed **1/1** before the full run.

Commands:

```sh
dotnet build CoreBanking.slnx --configuration Release --no-restore --verbosity minimal
dotnet test tests/CoreBanking.Contracts.Tests/CoreBanking.Contracts.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --logger "console;verbosity=normal" \
  --logger "trx;LogFileName=contracts.trx" \
  --results-directory TestResults/contracts \
  -- RunConfiguration.TreatNoTestsAsError=true
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --logger "console;verbosity=normal" \
  --logger "trx;LogFileName=aspire-final-3.trx" \
  --results-directory TestResults/aspire-final-3 \
  -- RunConfiguration.TreatNoTestsAsError=true
```

The full-suite invocation above has no filter and no static skips; the report
is ignored under `TestResults/`. The contracts report is
`TestResults/contracts/contracts.trx`.

The first completed unfiltered run after the Finance process-tree fix had
**340 passed, 1 failed, 0 skipped**: the month-end test timed out waiting for
Finance to close the period. A projection-freshness wait alone did not resolve
the failure. A subsequent diagnostic run showed the shared Aspire fixture also
contained historical Finance `AccountOpened` journal facts for which Accruals
had no corresponding account snapshots. The period-close handler correctly
required daily receipts for all opening products on or before the period end,
so selecting the latest month end accidentally included unrelated earlier
test data. The test now chooses a completed month end before the earliest
pre-existing synthetic account opening date, then waits for the period's own
Accruals snapshots and completion receipts. This keeps the real daily accrual,
multi-currency capitalization, replay, period-close, and balanced projection
assertions intact while isolating the scenario's business date. No production
code changed.

Before the final Aspire run, fixed test/AppHost ports `18080–18087` and dashboard
port `15888` were clear. After fixture disposal, those ports remained clear;
`podman ps -a` and the volume inventory were empty. No process or container was
terminated manually, and the six pre-existing Finance processes and unmatched
orphans were left untouched. No dependencies were installed; no `.squad` state
was edited, and no commit or push was made. `git diff --check` passed.

## Production Party and Products Alba HTTP — 2026-11-01

This bounded follow-up adds **13 tests** in
`PartyProductProductionHttpTests`, with one shared
`PartyProductProductionHttpFixture`. Both production entrypoints are web apps
with existing public partial `Program` types; test project-reference aliases
are sufficient. The tests execute the actual Party and Products Programs with
all discovered Wolverine.HTTP endpoints, production realm readiness,
authentication/authorization, tenant routing, Marten transactions, local
handlers and async projections. No production code, packages or authentication
stub was added. Tokens come from the existing `IdentityProbe` and disposable
Keycloak realms; production JWT signature/issuer/audience/lifetime validators
remain enabled.

The existing serialized Aspire collection supplies disposable infrastructure.
An unpredictable per-run schema isolates both contexts' master and two bank
databases (six databases total), including Marten events/documents and Wolverine
storage. Fixed synthetic business dates come from `SyntheticTestData`.
Random product names/IDs and isolated Party IDs avoid coupling to persistent
shared-topology data or today's business date. The customer-own-profile cases
use the real token's Party ID **only in the owned schema**, not the production
Aspire Party schema. Live token expiry and bounded readiness/projection waits
retain the already accepted fixture exceptions.

In-process hosts run solo with external Wolverine transports disabled. The
external Aspire services remain the only production Rabbit consumers.
Successful local writes, local Party onboarding/KYC execution and async
projections are covered; cross-context broker publication/delivery, Accounts
eligibility/catalog forwarding and clustered durability are **not** asserted by
these Alba tests. Existing related Aspire tests retain their independent broker
coverage.

### Route and policy matrix

All rows below are exercised for **both `demobank` and `harborcu`**. Let
`P = /api/tenants/{tenantId}/parties` and
`D = /api/tenants/{tenantId}/products`. No unscoped variants are registered.

| Production route | Success / expected response | Representative failures and boundaries |
| --- | --- | --- |
| `POST P` | `201`, exact Location, Party/onboarding IDs; persisted registration and eligible state | Anonymous or modified signature `401`; ops/customer/auditor `403`; foreign or unknown tenant `403`; empty Party ID/non-synthetic inputs/invalid idempotency key `400`; duplicate `409` with exact error |
| `GET P/{partyId}/onboarding` | `200`, exact Party/case IDs and `Eligible` after projection catch-up | Anonymous/tampered `401`; ops/customer `403`; tenant mismatch `403`; absent/foreign-bank Party `404` |
| `GET P/{partyId}/profile` | `200`, persisted replacement name/ID; teller, auditor and real owning customer allowed | Anonymous/tampered `401`; ops and non-owning customer `403`; tenant mismatch `403`; absent/foreign-bank Party `404` |
| `PUT P/{partyId}/profile` | `200`, exact replacement name and persisted document | Anonymous/tampered `401`; ops/customer/auditor `403`; tenant mismatch `403`; absent/foreign-bank Party `404`; null profile `400` with problem JSON content type |
| `POST P/{partyId}/kyc` | `202`; tracked local KYC processing; eligible projection remains readable | Anonymous/tampered `401`; ops/customer/auditor `403`; tenant mismatch `403`; absent/foreign-bank Party `404` |
| `POST D` | `201`, exact Location, nonempty product ID and draft version zero | Anonymous/tampered `401`; customer/auditor `403`; tenant mismatch `403`; invalid name/key `400` with exact errors |
| `POST D/{productId}/versions` | `201`, version 1; persisted terms | Anonymous/tampered `401`; customer/auditor `403`; tenant mismatch `403`; absent/foreign-bank product `404`; invalid rate `400`; same effective date `409` with exact error |
| `POST D/{productId}/versions/{productVersion}/publish` | `200`, exact product ID; persisted published version | Anonymous/tampered `401`; customer/auditor `403`; tenant mismatch `403`; absent/foreign-bank product or missing version `404` |
| `GET D/{productId}` | `200`, exact ID/name, publication and retirement state; ops/teller/customer-service/auditor allowed | Anonymous/tampered `401`; customer `403`; tenant mismatch `403`; absent/foreign-bank product `404` |
| `GET D?asOf=yyyy-MM-dd` | `200`, exact product ID/name/version/terms; four read roles allowed; before-effective and retired products excluded; foreign-bank non-disclosure | Anonymous/tampered `401`; customer `403`; tenant mismatch `403`; missing/malformed/default date `400` with exact error |
| `POST D/{productId}/retire` | `200`; persisted retired aggregate and catalog exclusion | Anonymous/tampered `401`; customer/auditor `403`; tenant mismatch `403`; absent/foreign-bank product `404` |
| `GET /api/parties`, `GET /api/products` | `404`; startup metadata also confirms no unscoped aliases | Not invented endpoints or additional customer restrictions |

Party registration/profile replacement uses `customer-service` in the
successful workflow; teller registers the independent error-case Party.
Products writes use ops. These are meaningful policy boundaries, not an
exhaustive every-role/every-input Cartesian matrix.

### Persistence and no-write assertions

Success checks load actual tenant-scoped Marten aggregates/documents, not
synthetic endpoint responses. The opposite bank's store cannot load the
new Party/product. Local Party work uses Wolverine tracking with a 30-second
ceiling. Bounded `DurabilityProbe.UntilAsync` conditions wait for the relevant
Party onboarding and Products aggregate projections; no new fixed sleeps are
introduced.

The fixture uses the existing `IdentityProbe` stable-row snapshot strategy,
scoped to its owned schemas: complete ordered rows from `mt_events`,
`mt_streams`, `mt_doc_*` and `wolverine_outgoing_envelopes` in all six databases.
After relevant local work/projections settle, read-only/denied/error requests
must leave these rows unchanged. SHA-256 digests replace raw snapshot strings
in assertions, so failures cannot print serialized envelopes. Mutable
durability-node/progression bookkeeping is intentionally outside the
business/event/outbox invariant. This is local-schema evidence, not a snapshot
of all external Aspire services or an assertion about concurrent broker work.

### Exact validation

```sh
dotnet build CoreBanking.slnx --configuration Release --no-restore --verbosity quiet
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~PartyProductProductionHttpTests|FullyQualifiedName~PartyProfileTests|FullyQualifiedName~ProductCatalogTests|FullyQualifiedName~AccountProductionHttpTests|FullyQualifiedName~AccountAuthorizationHttpTests' \
  --verbosity quiet
```

- Initial compilation of the new tests failed on a local `ProductTerms`
  name collision, an incorrect registration-response type and an unavailable
  assertion extension. These test-only errors were corrected before execution;
  no production bug or dependency installation was required.
- First successful combined run: **108 passed, 0 failed, 0 skipped**, adapter
  duration **1m40s**. The same selector was repeated after adding tampered JWT
  signatures and malformed idempotency-key assertions.
- Final run: **108 passed, 0 failed, 0 skipped**, adapter duration **1m38s**.
  Actual UTC timestamps: **2026-11-01T17:06:09Z–17:08:02Z**, **113 seconds wall
  time** including fixture startup/disposal. This uses the actual machine clock,
  not the earlier supplied kickoff timestamp.
- Breakdown: new Party/Products **13**, existing Party profiles **39**, Product
  catalog **16**, production Accounts **24**, synthetic-claim Accounts
  authorization **16**. The last class is still synthetic-claim coverage; it is
  not reclassified as real-JWT validation.
- Final incremental Release solution build: **0 errors, 17 NU1507
  package-source warnings**, **0.85s**. Builds before the passing runs also
  succeeded.
- No fast-selector execution or full regression was performed for this block.
  Historical **341/341**, fast **123/123** and affected integration **26/26**
  results remain historical and are not post-change full-suite evidence.
  CI's existing unfiltered infrastructure stage already includes the new class;
  it must remain outside the infrastructure-free selector.

### Ownership cleanup and remaining limits

At initial inspection (**2026-11-01T16:59:22Z**), ports `18080–18087`/`15888`
had no listeners and Podman had no running containers. Before the final
repeat, ports were again clear and the container/volume inventories were
empty. At final cleanup inspection (**2026-11-01T17:08:39Z**), ports remained
clear and `podman ps -a` / volume inventories were empty. Each new host was
disposed and its owned schema dropped with an explicit absence check in all
six databases. Aspire disposed its own topology. No process/container was
terminated manually, no volumes were deleted manually, and unrelated Finance
processes were not inspected through arguments, stopped or changed.
`git diff --check`, including whitespace checks of both new files, passed.
No `.env` reads, secret/token/connection-string/envelope output, `.squad`
writes, new agents, commits or pushes were performed. Pre-existing dirty
Platform history and memory audit/index were preserved.

This completes the selected Party/Products production HTTP block. Broader
At this stage, E9-S1 was partial; the next bounded block was production Finance/Accruals
HTTP coverage. This evidence does not claim a complete role/input matrix,
successful Accounts opening through Alba, or broker delivery through the
isolated hosts.

### Production Finance and Accruals Alba HTTP — 2026-11-01

The bounded Finance/Accruals HTTP gap now uses the actual public `Program`
entry points through Alba, with real Keycloak-issued JWTs, fixture-provided
PostgreSQL and the production Marten/Wolverine registrations. The shared
`ProductionHttpFixtureSupport` configures the same isolated host pattern used
by the Party/Products fixture rather than adding a second fixture framework.
Each context uses a unique per-run schema across its master and both bank
databases. Test hosts run in solo mode with external Wolverine transports
disabled; the existing Aspire-owned processes remain the only Rabbit
consumers. No broker send/receive or cross-context delivery is inferred.

Finance seeds one balanced synthetic journal, one closed-period event and one
statement-revision event per bank through its production Marten store, then
waits on the real trial-balance and statement projections. Both banks verify:

- Actual route discovery, production health/resource readiness, and persisted
  `GET /api/finance/trial-balance` values including projection target,
  position and `isCurrent`. Projection freshness is part of this response;
  no separate projection-state route is claimed.
- Persisted `GET /api/finance/periods/{periodId}` and
  `GET /api/finance/accounts/{accountId}/statements/{statementId}` responses,
  including tenant IDs, watermarks/revisions and projection freshness.
- Missing and cross-tenant period/statement behavior (`404`), plus
  representative read authorization (`401` anonymous, `403` teller).
- Finance `POST /api/finance/periods/close` and
  `POST /api/finance/statements` authorization, tenant mismatch and invalid
  input behavior, and their accepted `202 queued` response. Tracked outgoing
  envelopes retain tenant, human actor, subject, issuer and publisher metadata.
  A queued close is deliberately checked to remain absent from the queried
  period state; a queued issue remains absent from statement projection state.
  This block does not rerun or claim the existing receipt-gated full close and
  statement workflow.

Accruals verifies production discovery of
`POST /api/tenants/{tenantId}/accruals/daily` and the Development-only
`POST /api/dev/tenants/{tenantId}/accruals/month-end` route. Both banks test
real JWT authorization, route-tenant mismatch, invalid run key/date, and
`202 queued` responses. Tracked root commands preserve tenant and initiating
user metadata separately from Accruals' service actor. The month-end trigger
uses the synthetic 2026-10-31 cutoff and the daily tests use fixed October 2026
dates; neither uses shared fixture account data. The test asserts the accepted
root command, not completion of a capitalization batch, Finance close, or
downstream Accounts/Finance workflow.

Read-only and rejected calls compare stable hashes of business, event and
outbox rows across the six isolated Finance/Accruals databases. Teardown
disposes both Alba hosts even if one disposal fails, drops only the test-owned
schema, and verifies its absence in every configured database.

Final Release command and result:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --configuration Release --no-restore \
  --filter 'FullyQualifiedName~FinanceAccrualsProductionHttpTests|FullyQualifiedName~PartyProductProductionHttpTests|FullyQualifiedName~AccountProductionHttpTests' \
  --verbosity quiet
```

Final combined selector: **44 passed, 0 failed, 0 skipped**, with **17 seconds**
reported by the test adapter: Finance/Accruals 7, Accounts 24 and Party/Products
13. Release build completed with **0 errors and 16 NU1507 package-source
warnings**. An earlier attempt with the same selector had one failure because
the new readiness assertion expected a `BankRealmReadiness` service that
Finance does not register; the assertion now checks Finance's actual
`ResourceSetupHostService` and `MartenActivator` registrations and Accruals'
`BankRealmReadiness`. The corrected targeted route test passed, then the
combined selector passed as recorded above.

At **2026-11-01 12:24 EST**, the guarded ports `18080–18087` and `15888` were
clear and `podman ps -a` showed no containers. The fixture verified schema
cleanup; no process or shared container was manually stopped, and no existing
shared data was reset. No `.env` files were read; credentials and tokens stayed
in memory. The CI unfiltered infrastructure stage already includes this
fixture, so no CI fast-selector change is needed. The full suite was not rerun:
historical **341/341** evidence predates this block. At that stage, broader
E9-S1 remained partial because its fast-rule scope was unaccepted. The later
367/367 regression and explicit accepted scope supersede that disposition.

## Post-E17 verification gate — 2026-11-01

After `e17d8dc` and its accumulated production HTTP/fast-guard additions, the
Release solution build, contracts stage and current CI fast selector were
rerun. The build completed in **0.68s** with **0 errors** and **17 NU1507**
multiple-package-source warnings. All test invocations used Release,
`--no-build --no-restore`, the workflow's current selector, and
`RunConfiguration.TreatNoTestsAsError=true`.

- `CoreBanking.Contracts.Tests`: **64/64 passed**, **0 failed**, **0 skipped**,
  **0 not executed**; test adapter duration **92ms**, wall time **1.22s**.
  Final report: `TestResults/e9-contracts/e9-contracts-final.trx`.
- Current CI fast selector from
  `.github/workflows/core-banking-ci.yml`: **123/123 passed**, **0 failed**,
  **0 skipped**, **0 not executed**; test adapter duration **943ms**, wall
  time **2.05s**. Final report:
  `TestResults/e9-fast/e9-fast-final.trx`.

The unfiltered Release `CoreBanking.Tests` suite was **not started** in this
verification block. Before a full run, guarded ports `18080–18087` and `15888`
were clear and `podman ps -a` plus the Podman volume inventory were empty.
However, a repository-rooted Aspire CLI process and multiple localhost
CoreBanking listeners on other ports were already active, and their owner or
purpose could not be established without inspecting sensitive process
arguments or disrupting them. They were left untouched; no attempt was made
to collide with a possible live CritterWatch/AppHost session. This is a
deferred gate, not a passing full-suite result. The historical **341/341**
unfiltered result above predates these additions and must not be reported as
post-E17 validation. Rerun the unfiltered suite only after the existing
processes are confirmed inactive by their owner.

No dependency restore, `.env` read, process/container stop, commit or push was
performed. Test reports are ignored under `TestResults/`. The README's test
commands already match the workflow; no command update was needed.

### Authorized cleanup and completed accumulated regression — 2026-11-01

The preceding shared-runtime blocker is **resolved**. Brad explicitly
authorized stopping the other repository-related Aspire/CoreBanking processes
to run the tests. Safe `ps` PID/PPID/user/executable-name and `lsof` working-
directory/listener checks established that Aspire PID **68557** belonged to
`brad` and had this repository as its working directory. Twenty orphan Finance
executables also belonged to `brad`, had exact executable paths under this
repository's Finance Debug/Release outputs, and had the Finance source
directory as their working directory. Their PPID was 1; no unsupported
historical parent-lineage claim is made.

The Aspire root was sent `TERM` first and its exit was verified. Each of the
following positively identified Finance PIDs was then individually rechecked,
sent `TERM`, and observed to exit within a 30-second per-process bound:
**7700, 18247, 22525, 25227, 25968, 27128, 27735, 28813, 30600, 33298, 37203,
50153, 51499, 51994, 52928, 53347, 53811, 65980, 87516, 95869**. No force kill,
name-based kill, unrelated process stop, container purge, volume deletion or
data reset was used. IDE/.NET tooling, Podman machine processes and unrelated
listeners were left alone. Before tests, no repository Aspire/CoreBanking/DCP
runtime remained, the former Finance listeners and guarded ports
`18080–18087`/`15888` were clear, and Podman container/volume inventories were
empty.

The first **unfiltered** invocation completed with **125 passed, 242 failed,
0 not executed** out of **367**, in a TRX interval of **3m14.92s**. All 242
failures reported the same shared `AspireFixture.InitializeAsync` failure:
the initial Accounts `/health` request exceeded `HttpClient.Timeout`
(100 seconds), at `AspireFixture.cs` lines 61/105. This was a startup/readiness
failure, not 242 independently observed business-rule failures. No terminating
service exception or definitive reason for the initial readiness delay was
established. Its completed report remains
`TestResults/e9-post-e17-full/e9-post-e17-full.trx`.

A bounded `PlatformSmokeTests` reproduction then passed **5/5**, **0 failed,
0 not executed**, with **34.30s wall time**. This targeted probe is not called a
full suite. Its report is `TestResults/e9-startup-probe/e9-startup-probe.trx`.
Its services exited naturally within the post-disposal check; no additional
manual signals were needed. After confirming clear ports and empty Podman
inventories again, one final unfiltered repeat passed:

- **Total 367, executed 367, passed 367, failed 0, not executed 0**.
  All **367 individual result outcomes** are `Passed`; there are no skips,
  exclusions, aborted/error/timeout counters or diagnostic substitutions.
- Final TRX interval: **2026-11-01 12:57:11.918518–13:11:35.992531 EST
  (-05:00)**, **14m24.07s**. This is below the CI full-stage 25-minute bound.
  Per-test console progress continued through the run.
- Report: `TestResults/e9-post-e17-full-final/e9-post-e17-full-final.trx`.
  The report includes **44 production HTTP cases** across all five contexts,
  alongside the fast, broker, persistence, tenant, recovery and smoke coverage.
- The previously verified Release build (**0 errors/17 NU1507 warnings**),
  complete contracts (**64/64**) and current CI fast selector (**123/123**)
  remain applicable: no source, fixture, dependency or manifest was changed
  between those stages and this full repeat.

Final command (no filter):

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --configuration Release --no-build --no-restore \
  --logger "console;verbosity=normal" \
  --logger "trx;LogFileName=e9-post-e17-full-final.trx" \
  --results-directory TestResults/e9-post-e17-full-final \
  -- RunConfiguration.TreatNoTestsAsError=true
```

At **13:11:45 EST**, no owned test/service/Aspire/DCP process remained, guarded
ports and former Finance listeners were clear, and `podman ps -a` plus the
volume inventory were empty. Fixture schema-drop/absence and no-write
assertions passed as part of the completed suite. The existing owned-launcher
process-tree restart correction and `AssertFinanceRunning` guards were not
altered. No test was changed, skipped or weakened, and no production code,
credential handling or database cleanup policy was changed.

The current accumulated full-regression gate is closed by **367/367**; the
earlier **341/341** result and startup-blocked attempt remain historical.
At that verification stage, E9-S1's broad fast-rule scope was still
unaccepted. Brad's subsequent scoped acceptance below closes that disposition
without widening the verified rule inventory. GitHub Actions execution, visual UI validation and paid
CritterWatch actions are not claimed. No commit, push or `.squad` writes were
performed; generated reports remain ignored.

## Accepted E9-S1 example scope — 2026-11-01

Brad explicitly accepted: “Accept current fast guards plus real-persistence
integration coverage as the example’s E9-S1 scope, documenting limitations.”
E9-S1 is therefore **complete for this finite teaching-example scope**:

- Documented fast Finance/GL, Product, Accruals, Party and DepositAccount
  invariant/reducer tests, plus production-wired Accounts lifecycle,
  transaction, customer ownership and Product publication guards.
- Real PostgreSQL/Marten command integration coverage for persisted decisions,
  transaction/no-write behavior, onboarding and product terms, with broker,
  duplicate/retry/replay and projection evidence kept distinct.
- Production Alba hosts for Accounts, Party, Products, Finance and Accruals
  over isolated schemas and real Keycloak JWT validation for both banks,
  with context-appropriate persisted responses and representative
  policy/tenant/error coverage.
- The accepted shared synthetic data/tenant/clock contract, including its
  documented live JWT expiry, schedule/current-calendar, historical
  period/replay, run-isolation and lifecycle deadline exceptions.

The existing **367/367** unfiltered Release report, **64/64** contracts and
**123/123** current CI fast selector substantiate the implemented scope.
Acceptance is documentation-only: no new tests, builds or runtime checks were
performed for this disposition.

Limitations remain unchanged: this is not exhaustive unit coverage of every
business command, a requirement for separate per-context projects, universally
wall-clock-free tests or deterministic production fact stamping. The isolated
synthetic-claim Alba fixture does not validate JWT signatures/lifetimes.
Production Alba hosts disable external transports and queued `202` responses
do not prove a completed close, statement, accrual or broker delivery; separate
persisted/broker tests provide that evidence. Representative authorization
cases and the existing E11 tests do not claim an exhaustive token/role/route
cross-product matrix. Headless authorization-code/PKCE checks are not visual
browser/UI automation. GitHub Actions execution, licensed CritterWatch
operator actions, real KYC/banking/rails, and production/compliance readiness
remain unclaimed; they are not blockers for the accepted E9-S1 example scope.

No E9-S1 tasks remain unchecked. A subsequent documentation-only reconciliation
of the implementation plan's aggregate gates checked **23 of 28** explicit
items and left **5 required items open**: full package/API compatibility
verification, the exhaustive identity negative matrix, a literal fresh-clone
run, a non-empty failure-state view in CritterWatch, and the demo's matching
full identity matrix. The [plan's reconciliation](../plans/05-core-banking-implementation-plan.md#aggregate-reconciliation-disposition)
records evidence and next verification for each. It replaces the prior
unreconciled 10-item Definition of Done and 14-item demo-readiness status and
corrects the stale `northbank` and frozen demo-clock wording to match the
provisioned `demobank`/`harborcu` fixtures and accepted live-clock exceptions.
This later status change adds no tests and does not change E9-S1 scope.
Optional unverified GitHub Actions execution, visual banking-UI automation,
licensed CritterWatch operator actions, real KYC/banking/rails, and
production/compliance readiness remain unclaimed and are not counted as
required open gates.
