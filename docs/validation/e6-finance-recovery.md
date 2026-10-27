# E6 Finance posting, statement snapshots, and projection recovery

## Evidence

`FinanceJournalRecoveryTests.PostingPipelineRejectsAnUnbalancedJournalWithoutPersistingAnySideEffects`
dispatches both balanced and unbalanced `GLJournalPosted` proposals through a
test-only Wolverine handler in an isolated host. The test handler calls the
same production `GLJournalPosting.StartStream()` seam used by Finance's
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
