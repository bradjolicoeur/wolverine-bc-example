# E6 Finance posting and projection recovery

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

## Targeted validation

```sh
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity quiet
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~FinanceInvariantTests' --verbosity quiet
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~FinanceJournalRecoveryTests|FullyQualifiedName~GeneralLedgerTests|FullyQualifiedName~FinancePeriodStatementTests' --logger 'console;verbosity=normal'
```

Results: test project build succeeded with 0 errors (the repository's existing
`NU1507` package-source mapping warning); Finance invariants passed **10/10**;
the combined targeted Aspire integration selectors passed **6/6**, including
both posting/rebuild tests, both General Ledger tests, and both
FinancePeriodStatementTests. The run used the Podman-backed fixture after
confirming fixed ports were free; fixture-owned containers and unique test
schemas were cleaned up.
