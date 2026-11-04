# E6 Finance posting, statement snapshots, and projection recovery

## Evidence

`FinanceJournalRecoveryTests.PostingPipelineRejectsAnUnbalancedJournalWithoutPersistingAnySideEffects`
dispatches both balanced and unbalanced `GLJournalPosted` proposals through a
test-only Wolverine handler in an isolated host. The test handler calls the
same production `GLJournalPosting.StartStreamAsync()` seam used by Finance's
account-opening, account-transaction and accrual handlers. The host uses
Wolverine's Marten transaction integration and the production
`MartenConfiguration.Configure` registration. The balanced stream persists
once; the unbalanced proposal fails in the actual handler pipeline, with no
event stream, statement document, or extra trial-balance effect.

There is no external Finance input that accepts arbitrary journal lines:
production handlers map validated account/accrual facts to balanced entries.
The test seam therefore exercises the real validate-and-start-stream boundary
with a deliberately malformed proposed journal; it does not claim that a
normal external account fact can independently create an unbalanced journal.

`FinanceJournalRecoveryTests.RebuildingFinanceProjectionsRecoversEachTenantFromImmutableEvents`
uses the production Finance projection configuration and types in a unique
test-owned schema over the provisioned `finance-demobank` and `finance-harborcu`
databases. It appends immutable journal and statement-revision events, waits
for async projections, then invokes Marten's supported per-database
`BuildProjectionDaemonAsync` / `RebuildProjectionAsync` APIs for both read
models in each tenant database. It verifies exact balances (USD 125/-125 and
CAD 75/-75), two statement revisions and their source IDs, event sequence
watermarks, projection progress at the event-store position, and unchanged
event counts after rebuild. The two test-owned schemas are dropped on
completion; production schemas and stored events are not truncated or reset.

## E6-S2 captured statement snapshots and independent lag

`FinanceJournalRecoveryTests.StatementSnapshotsMatchSourceFactsAndRecoverFromIndependentProjectionLag`
runs for **demobank/USD** and **harborcu/CAD**, reusing the same isolated
Wolverine/Marten harness and production Finance projection registration. Each
case uses both physical tenant databases and its own unique schemas.

The test posts known balanced Finance journals through the transactional
posting probe. Expected statement lines are explicit source IDs, transaction
IDs, dates, currency, account and signed amounts, not a copy of the production
filter. They include January 1 opening **100.00**, January 15 withdrawal
**-12.50**, and January 31 credit **2.25**, in order. Deliberate exclusions
cover December 31, February 1, missing business date, another account, another
product, another product version, and a journal with the same account/product
identifiers in the other tenant database.

Issuance and reissue run the actual production handlers through Wolverine's
Marten transaction pipeline. After the first snapshot:

1. The test stops only `TrialBalanceReadModel:All` on the host's existing
   tenant daemon via `IProjectionCoordinator.DaemonForDatabase` /
   `StopAgentAsync`. A later-recorded January 20 credit **1.75** advances the
   journal target beyond projection progress. The production trial-balance
   GET method returns `IsCurrent=false`; reissue rejects the stale balance
   without appending a statement event or changing the original revision.
2. `StartAgentAsync` resumes that shard; bounded condition polling observes
   current progress at or beyond the journal target. The test then stops only
   `StatementReadModel:All`, leaving the recovered trial-balance gate open.
   Reason-coded reissue persists revision 2 with exactly the original lines
   plus the late credit, at the new captured journal watermark.
3. Before statement-shard recovery, the production statement GET method returns
   revision 1 with `IsFresh=false`, its old document position, and the new
   revision's sequence as the target above progress. Restarting the shard and
   waiting for fresh revision 2 proves recovery, exact line contents, immutable
   revision 1, target/position watermarks, exactly two statement events, and
   one event per posted source journal. Tenant-source/statement leakage is
   explicitly rejected.

There are no arbitrary projection sleeps, fabricated SQL progression rows,
shared-data resets, second competing daemons, or production test endpoints.
The host owns the daemon it controls, so stopping a shard cannot race with a
production service daemon in the same schema.

### Semantics and test-seam limits

This is captured snapshot/revision evidence, **not** a parameterized as-of
statement API or recorded-time historical statement query. The test asserts
that the late event's Marten `Timestamp` and sequence follow the original
issuance/captured watermark despite its earlier January business date.
Business-date inclusion and recorded-position cutoff are distinct; period
close does not freeze future issuance at the close watermark.

The isolated harness seeds a closed-period event directly; the existing
`FinancePeriodStatementTests` exercise authenticated HTTP close gates,
receipts, issue/replay/reissue, late accrual delivery and tenant isolation.
The new tests invoke the real statement command handlers using test-owned
trusted delivery headers, and the real GET methods with test-owned principals;
they do not exercise HTTP JWT middleware or production broker delivery.
Synthetic journals are Finance-owned source facts, not claimed evidence of
every upstream Accounts/Accruals mapping. No production behavior or contracts
were changed.

## Targeted validation

```sh
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity quiet
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~FinanceInvariantTests' --verbosity quiet
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~FinanceJournalRecoveryTests|FullyQualifiedName~GeneralLedgerTests|FullyQualifiedName~FinancePeriodStatementTests' --logger 'console;verbosity=normal'
```

E6-S2 measured results (2026-10-27): test project build succeeded with **0
errors**, **16 warnings**, all the repository's existing `NU1507`
package-source mapping warning; Finance invariants passed **10/10**. One
sequential combined targeted Aspire run passed **8/8**: two posting/rebuild
tests, two new tenant-specific snapshot/lag cases, two General Ledger tests,
and two FinancePeriodStatementTests. The run used the Podman-backed fixture
after confirming fixed ports were free; fixture-owned resources and unique
test schemas were cleaned up, and no fixture HTTP listener remained afterward.
No full-suite run is claimed. E6-S1's preceding combined run was **6/6**.

## Portal read-model slice 5 (2026-11-04)

Finance now exposes the bounded account statement collection at
`GET /api/finance/accounts/{accountId}/statements?page=1&pageSize=20` and
`GET /api/finance/periods/{periodId}/readiness?periodStart=yyyy-MM-dd&periodEnd=yyyy-MM-dd`.
The collection preserves distinct statement identities with identical periods, sorts
period end/start descending then ID, and reports tenant-local `StatementReadModel:All`
progress against the latest committed statement revision, including on empty pages.
A temporarily empty/stale page does not imply Accounts absence or issuance failure.
Statement artifact, collection, closed-period, readiness and trial-balance reads use
`FinanceRead` (`ops` or `auditor`). Auditors remain unable to issue/reissue/close.
No BFF or UI route changes belong to this slice.

New statement revisions persist an optional additive `Balances` snapshot in the
same event as their lines and watermarks. Opening is the customer-signed Finance
**deposit-liability ledger balance** strictly before period start; closing adds
inclusive-period movements. Cash/expense/income paired legs are excluded. The
calculation uses all account product-version history in one currency at one captured
committed journal watermark, verifies requested opening product provenance and the
direct-ledger closing invariant, and preserves negative and real zero balances.
Statement issuance still requires a closed period and present, fresh, balanced
Finance trial-balance evidence plus consistent account currency evidence. A balance
snapshot is emitted only when one dated `AccountOpened` fact proves the requested
product/version and all relevant liability history has business dates. Missing or
legacy opening provenance/dates make `Balances` null (`balanceStatus: "Unavailable"`);
they do not block otherwise-valid issuance, and Finance never guesses from today's
ledger or Accounts balance. This ledger balance includes recorded interest/fees and
is not an Accounts available/held/capitalized-cash balance.

Legacy JSON without `Balances` remains readable as `balanceStatus: "Unavailable"`.
Rebuild `StatementProjection` independently in both tenant stores after deployment
to synchronize current fields from full revision history; rebuild never queries the
ledger or upgrades legacy revisions. Explicit reissue is the only legacy upgrade:
it recalculates at a new watermark, appends a revision with reason/replacement, and
retains every prior snapshot, including null. Initial-issue replay remains a no-op.
Reissue uses optimistic `FetchForWriting`; stream collisions and failed concurrency
transactions have bounded Wolverine retries with fresh sessions. This is **not**
automatic HTTP retry/reissue or new retry-key protection: every separately accepted
reissue call still appends another revision, so callers must not blindly replay it.

Readiness and close share `AccountingPeriodEvidence`; missing daily product/currency
(or supported empty-currency) and capitalization receipts mean not observed, not
failed. Absent trial-balance evidence is false/unknown, not balanced. Readiness is
advisory and close revalidates. Both use a dedicated tenant-local PostgreSQL
`RepeatableRead` transaction after acquiring an exclusive tenant-local advisory
fence. Application journal writers take the shared transaction fence in
`GLJournalPosting.StartStreamAsync` **before sequence reservation**, holding it through
commit/rollback. If a writer is in flight, readiness immediately reports
`journalsInFlight: true`, stale/unknown trial-balance evidence, and unobserved receipts;
close refuses without persisting/publishing. A separate short fence transaction is
necessary so the evidence snapshot starts **after** lock acquisition, not before it.
The fence releases after cutoff capture; bounded journals, projection progression,
trial balance, receipts and period aggregate then come from the retained snapshot.
Close persists/publishes the captured cutoff, not a later statistics read. This
prevents an invisible lower journal from committing into the persisted prefix.
Subsequent writers reserve higher sequences. Rollback releases the fence, and the
fixed lock key cannot contend across tenant databases. No daemon gap timeout or
projection progress value is relied on for commit safety. New journal writer paths
and concurrent administrative inserts must follow the same helper/fence protocol.
Positions are Finance-local only; this neither freezes future journals nor establishes
a distributed snapshot.

Accruals adds the Operations-only
`GET /api/tenants/{tenantId}/accruals/accounts/{accountId}/input-status?businessDate=yyyy-MM-dd&sourceEventIds=...`.
It reads only the local transaction-maintained input document. At most 100 unique
canonical GUIDs are accepted; only requested IDs dated no later than the requested
business date are returned. Account opening's validated source identity is its
account ID. Missing snapshots return 200 with null opening fields/all IDs missing;
a high stream version or empty source list is never proof all inputs have arrived.

Slice tests use isolated auto-port PostgreSQL containers, the production Finance
and Accruals Alba hosts with test-owned authentication and external transports
stubbed, explicit projection rebuilds, actual old JSON, and deterministic optimistic
races. Real Finance posting handlers produce opening/deposit/withdrawal/interest/fee
journals whose signed amounts and arithmetic are reconciled through public artifact
reads in both banks. These are not live Aspire/Keycloak/RabbitMQ or historical runtime
seed validations. Existing Aspire route inventories include the new service routes;
those Aspire-only suites were not run for this slice.

```sh
dotnet build CoreBanking.slnx --no-restore -v quiet -clp:ErrorsOnly
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~FinanceSlice5' -v quiet
```

### Independent close/readiness race revision (Platform, 2026-11-04)

`FinanceSlice5ConcurrencyTests` wraps real Marten sessions using the same
`DispatchProxy` pattern as `PartyDirectoryConcurrencyTests`, without sleeps or
production test hooks. In both banks, a competing balanced journal commits either
after the balance read but before journals are queried, or after the final evidence
read (the old close's evidence/watermark gap). Close persists and publishes only the
original cutoff; readiness uses that same bounded target. The unprojected competing
journal remains outside it. All **8 race cases** passed.

Final validation after Platform's independent revision:

- Release `dotnet build CoreBanking.slnx --no-restore`: **0 errors, 19 warnings**.
- `FullyQualifiedName~FinanceSlice5`: **58 passed, 0 failed, 0 skipped** (includes
  all eight deterministic close/readiness race cases).
- Contracts project: **67 passed, 0 failed, 0 skipped**.
- Exact current CI fast selector from `.github/workflows/core-banking-ci.yml`:
  **143 passed, 0 failed, 0 skipped**.
- Finance/Accruals regression selector
  `FullyQualifiedName~Finance|FullyQualifiedName~Accrual|FullyQualifiedName~GeneralLedger|FullyQualifiedName~GLJournal`:
  **146 passed, 2 failed, 0 skipped (148 total)**. The statement issue/replay and
  both tenant recovery snapshot cases now pass. Legacy/missing opening evidence
  leaves `Balances` null without blocking issuance; dated journal movements across
  product versions remain in the statement as required by §6.

For the requested clean baseline, the same broader selector at HEAD `60f7e3e` in a
separate temporary worktree ran **88 passed, 2 failed, 0 skipped (90 total)**. The
same two failures remain after the slice-5 correction:
`HttpIdempotencyTests.SameKeyAndBodyReplaysOriginalResponseWithOneAccountStreamAndOneFinanceJournal`
and `FinanceServiceRestartTests.PendingFinanceInboxSurvivesServiceRestartWithoutDuplicateAccountOrJournal`.
They are pre-existing at HEAD, so neither was changed. The baseline worktree was
removed. No commit was created; fixture-owned containers were cleaned up.

### Consistent-snapshot race revision (Tester, 2026-11-04; superseded)

The shared evidence loader now explicitly begins a `RepeatableRead` Marten
transaction and queries event/projection positions through that same session.
The eight existing high-sequence races still use real sessions, wrapping the
store-created evidence session rather than the caller's write session.
Four additional deterministic cases cover close and readiness in both banks:
an external transaction appends and reserves a journal sequence, a higher
non-journal event commits, then the held journal commits immediately after the
cutoff query completes. A concurrent trial-balance document change is also made
in that gap. The captured snapshot excludes both changes; a subsequent snapshot
observes the missing opening receipt, stale journal target and unbalanced document.
No sleeps or production test hooks coordinate the race.

Negative control: rebuilding only into a separate configuration with
`ReadCommitted` in place of `RepeatableRead` made all **4 new race cases fail**
(two changed readiness targets; two close failures for the newly committed opening).
The source was restored immediately after the control build, and its generated
configuration outputs were removed. The fixed Release slice run passed **62/62**,
including all **12 deterministic races**.

Final Tester validation (Release, no restore):

- Solution build: **0 errors, 19 warnings**.
- `FinanceSlice5*`: **62 passed, 0 failed, 0 skipped**.
- Finance/Accrual/GeneralLedger/GLJournal selector: **150 passed, 2 failed,
  0 skipped (152 total)**. Only the same clean-HEAD-known HTTP idempotency and
  Finance restart failures listed above remain; neither was changed.
- Contracts: **67 passed, 0 failed, 0 skipped**.
- Exact current CI fast group: **143 passed, 0 failed, 0 skipped**.
- `git diff --check` passed. No commit; fixture-owned containers cleaned up.


### Commit-safe cutoff revision (Architect, 2026-11-04)

The preceding snapshot-only revision was rejected: it allowed close while an
invisible lower journal was inside its persisted sequence watermark. It is
**superseded**, not accepted evidence for commit safety. The current implementation
uses the shared-writer/exclusive-capture advisory fence described above and in
spec §6. Projection progress is a freshness guard, not a commit-order guarantee.

`ReservedLowerSequenceCommittingAfterCutoffCannotChangeSnapshotEvidence` now starts
a real fenced journal append in an externally owned PostgreSQL transaction, commits
a higher non-journal event, and checks both banks' readiness/close paths. While the
lower transaction is held, readiness reports journals in flight (also through the
production HTTP endpoint for Operations and Auditor), and close throws without
writing a period or publishing an event. After commit the evidence includes the
lower opening journal, reports its missing product completion and stale projection,
and only closes after completion plus projection rebuild. Both persisted and
published watermarks include that journal. The existing eight late-commit snapshot
races remain. Four additional tenant cases verify rollback releases the fence,
external transaction ownership survives session disposal, another tenant is not
blocked, and a capture fence blocks journal writers before sequence reservation.
A one-second cancellation bounds the blocked-writer test; readiness itself never
waits for a journal or guesses past a sequence gap.

Final Architect validation (Release, no restore; Podman for database/Aspire fixtures):

- Solution build: **0 errors, 19 warnings** (existing `NU1507` warnings).
- `FullyQualifiedName~FinanceSlice5`: **66 passed, 0 failed, 0 skipped (66 total)**.
- `FullyQualifiedName~Finance|FullyQualifiedName~Accrual|FullyQualifiedName~GeneralLedger|FullyQualifiedName~GLJournal`:
  **154 passed, 2 failed, 0 skipped (156 total)**.
- Contracts project: **67 passed, 0 failed, 0 skipped (67 total)**.
- Exact fast selector from `.github/workflows/core-banking-ci.yml`:
  **143 passed, 0 failed, 0 skipped (143 total)**.

The broader selector's only failures remain
`HttpIdempotencyTests.SameKeyAndBodyReplaysOriginalResponseWithOneAccountStreamAndOneFinanceJournal`
and
`FinanceServiceRestartTests.PendingFinanceInboxSurvivesServiceRestartWithoutDuplicateAccountOrJournal`:
both still report expected account-stream count 1, actual 2. No additional
regression failure occurred. TRX reports and build output are in the ignored
`TestResults/architect-slice5/` directory. `git diff --check` passed. No commit;
fixture-owned PostgreSQL/Keycloak/RabbitMQ containers were cleaned up.


### Statement capture fence revision (Architect, 2026-11-04)

The preceding close/readiness fence revision left statement issue and reissue
unprotected. Both now use the centralized `FinanceJournalFence.TryCaptureAsync`,
as does the existing close/readiness loader and the trial-balance journal cutoff
read. The helper takes exclusive capture in a short separate transaction, then
starts the repeatable-read evidence snapshot and captures the committed event
maximum. It releases exclusive capture before returning that retained snapshot.
Statements read their closed-period gate, trial-balance progress/document, and all
opening and movement journals from that snapshot; their persisted journal watermark
is the highest captured journal sequence. Statement append/save does not hold the
exclusive fence or acquire the journal shared-writer lock. Contention explicitly
refuses issue/reissue without publishing or modifying an artifact; trial balance
reports not-current with unobserved lines/cutoff instead of a false current result.

`StatementIssueAndReissueRefuseReservedLowerJournalsThenIncludeOpeningAndMovements`
covers both commands in both tenant databases. It holds real shared-fenced,
externally owned transactions containing lower reserved pre-period and period
journals, then commits a higher journal. Both commands refuse with the explicit
in-flight reason, preserving absent/old revisions and publishing nothing. After
commit and real trial-balance rebuild, retry includes the earlier journals under
the higher watermark: opening 150, movements 10 and 25, closing 185. Reissue keeps
revision 1 unchanged. A bounded save and successful exclusive probe before save
verify capture is released before persistence. There are no fabricated projection
progress rows or sleeps controlling this race. Four further tenant/date cases
commit a real shared-fenced journal after the captured trial-balance document read
and before journal selection. The retained snapshot excludes it from both opening
and movements; a later rebuilt capture includes it. These also prove a writer can
commit while the evidence snapshot remains open (the exclusive fence is gone).
The reserved-sequence cases exercise the contended trial-balance HTTP response too.

Audit: Accruals input evidence reads only its owner-local consumed fact snapshot
and explicit source IDs, never Finance journals or a journal cutoff. Finance
recovery/rebuild uses Marten's existing daemon to replay stored events into mutable
read models; there is no application recovery handler that captures a new immutable
journal-derived artifact. Trial-balance projection positions are daemon replay
progress, not a new artifact cutoff.
Statement projection/rebuild copies persisted balances rather than recalculating
at a new cutoff. No Finance journal backfill exists; unrelated Party/Accounts
metadata backfills read their own stores. Every application journal-watermark
reader found in Finance now enters the same capture helper. Future journal-derived
artifact/backfill builders must do likewise (spec §6).


Final statement-fence validation (Release, no restore; Podman):

- Solution build: **0 errors, 19 warnings** (existing `NU1507`).
- `FullyQualifiedName~FinanceSlice5`: **74 passed, 0 failed, 0 skipped (74 total)**.
- `FullyQualifiedName~Finance|FullyQualifiedName~Accrual|FullyQualifiedName~GeneralLedger|FullyQualifiedName~GLJournal`:
  **162 passed, 2 failed, 0 skipped (164 total)**.
- Contracts project: **67 passed, 0 failed, 0 skipped (67 total)**.
- Exact current CI fast selector: **143 passed, 0 failed, 0 skipped (143 total)**.

The only broader failures are the two previously established clean-HEAD baselines:
`HttpIdempotencyTests.SameKeyAndBodyReplaysOriginalResponseWithOneAccountStreamAndOneFinanceJournal`
and
`FinanceServiceRestartTests.PendingFinanceInboxSurvivesServiceRestartWithoutDuplicateAccountOrJournal`.
Both still fail on expected account-stream count 1, actual 2; no new regression
failure. Final TRX/build logs are in ignored `TestResults/architect-slice5/`.
`git diff --check` passed. No commit; fixtures cleaned up their owned resources.
