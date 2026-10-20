# E4 — Accounts lifecycle and sub-ledger validation

E4 adds eligible account opening with immutable product terms, a balanced
Finance opening journal, account postings and holds, asynchronous balance and
transaction projections, recorded-time replay, and reason-coded lifecycle
transitions.

## Evidence

- `dotnet build CoreBanking.slnx --no-incremental`: passed, 0 warnings and 0
  errors.
- `dotnet test tests/CoreBanking.Tests --no-build`: two consecutive full Aspire
  runs passed, 165/165 each, 0 skipped.
- `dotnet test tests/CoreBanking.Contracts.Tests --no-build`: passed, 56/56.
- Combined focused account-transaction and identity-token tests: passed, 20/20.
- Coverage includes late/backdated business-date postings, compensating postings,
  stable historical recorded-time balances, and equivalent UTC/non-UTC-offset
  timestamp boundaries.
- No Podman containers remained after the full test run.
- `git diff --check` and the scan for JWT/private-key patterns and accidental
  credentials passed.

An initial full run had one failure in the existing wrong-audience identity
test's database snapshot comparison. The snapshot helper now waits for
previously committed Accounts projections to catch up before taking its
baseline; it still compares event, outbox, and domain rows immediately after
the rejected request. The focused combined tests and both final full runs
passed.

## Demonstrated behavior

- Account opening requires same-tenant eligible-party state and a published
  product version effective on the requested business date. The event and
  Finance journal retain the immutable product terms snapshot.
- Account transaction operations are idempotent by tenant, key and purpose;
  postings and hold changes append events and publish stable transaction facts.
- Withdrawals and holds respect available funds. Frozen, dormant and closed
  accounts reject prohibited debits; close requires zero balance and no active
  holds.
- Balance and transaction read models expose stream versions and projection
  positions.
- Recorded-time replay uses persisted Marten event timestamps, not
  `OccurredAt` or business-effective date. Late/backdated postings remain
  append-only, and corrections are additional compensating events.
- Freeze, unfreeze, dormancy, reactivation and closure append reason-coded
  lifecycle events without changing prior postings.

## Deliberate limits

- The recorded-time replay currently loads the account stream and filters its
  events. Snapshot/index optimization is deferred until correctness is
  established and profiling demonstrates a need.
- The example documents compensating postings as the correction policy but
  does not add a dedicated correction endpoint.
- Amounts use `decimal` and two fractional digits for the synthetic USD/CAD/EUR
  demo; this is not a production banking or accounting implementation.
