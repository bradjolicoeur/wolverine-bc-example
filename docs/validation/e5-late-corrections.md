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
The extended integration case passed together with the period-close case in
the targeted `FinancePeriodStatementTests` run; results are recorded in the
[E6 Finance posting and projection recovery evidence](e6-finance-recovery.md).
`AccrualBatchTests` covers repeat-run idempotency.

## Recurring schedule and calendar validation

The production schedules use shared cron constants in
`AccrualScheduleDefinitions`: every calendar day at 17:00 New York time and
month-end candidates at 17:05 on days 28–31. `AccrualScheduleTests` passes the
same expressions through Cronos, verifies the spring/fall UTC cutoff shift,
and feeds generated occurrences through `ScheduledBankDayHandler`. Its
dispatch assertions cover leap and non-leap February, a 30-day month, a
31-day month, non-final candidate dates, weekend daily runs, and stable
occurrence-derived keys when handling is delayed. There is no holiday
adjustment.

`AccrualScheduleRestartTests` uses the Aspire fixture's PostgreSQL resource
with a test-owned Wolverine schema and a two-minute test schedule. It verifies
that a pending inbox envelope, occurrence timestamp, and deduplication id
survive stopping the first Wolverine host and starting a second host against
the same durable store, then verifies the persisted handler effect was
recorded once. This is runtime evidence for Wolverine/PostgreSQL recurring
scheduling and restart recovery; it does not restart the production
Accruals-service process or wait for its 17:00/17:05 production schedule.
`AccrualBatchTests` separately validates the actual accrual flow and replay
idempotency through AppHost.

Targeted validation:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccrualScheduleTests|FullyQualifiedName~AccrualAndFinanceClockTests'
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccrualScheduleRestartTests'
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccrualBatchTests'
dotnet build src/CoreBanking.Accruals.Service/CoreBanking.Accruals.Service.csproj --no-restore
dotnet build src/CoreBanking.Finance.Service/CoreBanking.Finance.Service.csproj --no-restore
```

Results: the calendar/clock selector passed **14/14**; the durable restart
integration selector passed **1/1** (1m37s); and the existing accrual batch
integration selector passed **1/1** (18s). Both integration selectors used the
Podman-backed Aspire fixture and completed sequentially with fixture-owned
containers cleaned up. The test build reports the repository's existing
`NU1507` package-source mapping warning.

Wolverine's `codegen test` command was attempted, but the service's startup
resource setup requires live PostgreSQL and RabbitMQ; the isolated dummy
endpoints refused connections before code generation ran. No Aspire fixture
or live resource was started for that code-generation attempt.
