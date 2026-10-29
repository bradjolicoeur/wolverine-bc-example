# E9-S1 — Finance journal and Product terms domain tests

## Scope and existing coverage

These bounded slices add fast domain tests in the existing `CoreBanking.Tests`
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

## Not proved

This run does not validate HTTP routing, Alba hosting, authorization, JWTs,
browser login, realm discovery, persistence, Marten timestamp replay, tenant
database isolation, projection lag/rebuild, or restart recovery. Merely
preserving business/source/posting metadata in memory does not prove a temporal
query or projection. Other domains' core rules and the broad E9-S1 checklist
remain open. E9-S2 and the E8 restart-recovery blocker are unchanged.
