# E5 late corrections and deterministic time

## Policy

- Scheduler occurrences determine the bank business date and stable run key.
  Delayed handling does not move a run to the current wall-clock date.
- A completed daily accrual date is immutable. A late account input retains
  its original business date and source metadata, but does not reopen or
  recalculate the completed batch.
- Finance accepts a valid late source fact with its original business date and
  records it at its actual posting time. The fact does not alter a period-close
  event or its watermarks, and does not mutate an already-issued statement.
- Once the Finance projection is current, an explicitly authorized reissue
  with a correction reason creates a new revision from a fresh snapshot and
  fresh watermarks. The original revision remains unchanged. There is no
  automatic next-open-period routing or rejection of legitimate delivered
  facts.
- Accruals and Finance use the injectable .NET `TimeProvider` for operation
  timestamps, with `TimeProvider.System` as an override-friendly default.
  Scheduler occurrence identity remains independent of that clock, and
  Marten continues to control persisted event `Timestamp`.

## Evidence

`AccrualAndFinanceClockTests` verifies occurrence-derived dates and keys, exact
in-test `TimeProvider` timestamps in the revision factory, and preservation of
earlier in-memory statement revisions. These unit tests do not exercise
message handling, persistence, or projection catch-up.

`FinancePeriodStatementTests` now delivers a late interest fact after close and
initial issue, waits for the trial balance projection, checks that the close
and original revision remain unchanged, and requests a reason-coded reissue.
It asserts the new revision contains the late source line with its original
business date, exact amount, currency, and newer watermarks.
This extended integration case has not been run with this change because the
live user AppHost occupies the shared fixture resources.
`AccrualBatchTests` covers repeat-run idempotency.

Targeted local validation:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccrualAndFinanceClockTests|FullyQualifiedName~FinanceInvariantTests'
dotnet build src/CoreBanking.Accruals.Service/CoreBanking.Accruals.Service.csproj --no-restore
dotnet build src/CoreBanking.Finance.Service/CoreBanking.Finance.Service.csproj --no-restore
```

The combined unit selector passed 12/12 tests and compiled the extended
integration case without starting its Aspire fixture. The test build reports
the existing `ASPIRE010` CLI-bundle configuration warning.

Wolverine's `codegen test` command was attempted, but the service's startup
resource setup requires live PostgreSQL and RabbitMQ; the isolated dummy
endpoints refused connections before code generation ran. No Aspire fixture
or live resource was started for validation.
