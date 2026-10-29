# E9-S1 — Finance journal domain tests

## Scope and existing coverage

This bounded slice adds fast domain tests in the existing `CoreBanking.Tests`
project, not a new test project or a new infrastructure fixture.
`FinanceInvariantTests` already checks balanced versus unbalanced journals and
Finance envelope provenance. `FinanceJournalRecoveryTests` and
`GeneralLedgerTests` exercise persistence/projections and posting flows through
Aspire. Existing identity and account HTTP tests also use Aspire/HTTP clients;
they are not Alba scenarios.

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

All new inputs are synthetic and fixed: no random IDs, wall-clock reads, sleeps,
signing keys, credentials, network calls or commercial services are required.
The selected classes are outside `AspireCollection`; running this selector does
not start an AppHost, container, browser, Keycloak, broker or database. No
user-owned resources were stopped or modified.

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

## Not proved

This run does not validate HTTP routing, Alba hosting, authorization, JWTs,
browser login, realm discovery, persistence, Marten timestamp replay, tenant
database isolation, projection lag/rebuild, or restart recovery. Merely
preserving business/source/posting metadata in memory does not prove a temporal
query or projection. Other domains' core rules and the broad E9-S1 checklist
remain open. E9-S2 and the E8 restart-recovery blocker are unchanged.
