# E10-S2 EOD and daily accrual walkthrough

**Validated:** 2026-10-31 (America/New_York)

**Result:** Passed the direct Finance EOD acceptance/audit request and separate
Accruals daily run, including event, durable receipt, journal, projection, and
stable-key replay checks. This validates only `02-end-of-day`; it does not
validate every walkthrough or establish that Finance EOD itself completes a
multi-stage close.

## Runtime and data provenance

Before startup, ports `18080–18087` had no listeners, `podman ps -a` was empty,
and `podman volume ls` showed no volumes. The documented Podman environment
and launch-profile command, `dotnet run --project src/CoreBanking.AppHost`,
started a validation-owned AppHost at approximately 13:46 EDT. Keycloak
discovery and the health endpoints for Accounts, Finance, Party, Products, and
Accruals all returned HTTP 200.

This was a fresh AppHost and fresh session-lifetime stores, not a reset of
existing data: there were no pre-existing containers or volumes, and no
volume/data deletion was performed. The runtime-created PostgreSQL, RabbitMQ,
Keycloak, and tunnel-proxy resources belonged to this AppHost. The HTTP calls
went directly to the documented local service ports; no Aspire test fixture,
integration-test proxy, or test host was used.

Authentication used only the checked-in disposable `demobank` Keycloak
fixture, with tokens acquired and held in memory for the individual HTTP
requests. No token responses, passwords, authorization headers, or connection
strings were printed or persisted. Read-only event and receipt queries were
run against the validation-owned PostgreSQL container; no database secret was
printed or saved.

The explicit daily business date was **2026-10-30**. The AppHost started on
2026-10-31 after the prior day's configured 17:00 New York recurring
occurrence. Recurring schedules do not backfill missed occurrences, so this
date avoided colliding with an automatic daily run; the AppHost was stopped
before the 2026-10-31 17:00 occurrence. The HTTP script and presenter notes
were updated to this explicit date and stable run key.

## Synthetic prerequisite and direct HTTP evidence

The prerequisites were created through actual local HTTP requests with fresh
synthetic identities. The non-secret run namespace was
`e10-s2-20261031-9d42c6a9`.

| Step | Result |
| --- | --- |
| Register synthetic Party and check onboarding | `POST /api/tenants/demobank/parties` returned HTTP 201; Party `d24960d1-8c74-65f1-3e5c-7a571703c11d`, case `25172c2e-33f5-4d73-b060-f67bcdd4b631`. Onboarding GET returned HTTP 200, `Eligible` / `SYNTHETIC_APPROVED`, version 2, position 4. |
| Draft, define, publish product | Product `3b724f68-572f-e25f-96d2-853c56d9e2b2`; draft and terms definition returned HTTP 201, publish returned HTTP 200. Catalog GET returned HTTP 200 with published, non-retired version 1: USD, 2.5% annual rate, `Actual365`, `ToEven`, zero monthly fee, effective 2026-01-01. |
| Open account and verify prerequisites | `POST /api/accounts` returned HTTP 201 for account `1d348cee-f481-5dc8-b3a6-bc8eba25fa1b`, USD 125.50, as of 2026-10-30. Its balance projection returned HTTP 200 at stream version 1 / projection position 1. The opening Finance journal returned HTTP 200 with cash +125.50 and deposit liability -125.50. |
| Submit Finance EOD once | `POST /api/ops/eod` returned HTTP 202 for job `cbdbad19-2d6a-41f8-bfc2-793230d4e96c`. The separate GET returned HTTP 200 with tenant `demobank`, service actor `finance-jobs`, and initiating actor `ops1`. The Finance event store contains one `end_of_day_run_started` event for this job. This is the accepted-job audit record only; it is **not** evidence of a completed multi-stage EOD workflow. |
| Submit daily accrual separately | `POST /api/tenants/demobank/accruals/daily` returned HTTP 202 and `status:"queued"` for `demobank:2026-10-30:Daily:calc-v1`. The account transaction projection then returned HTTP 200 with one `InterestAccrued` transaction dated 2026-10-30 for USD 0.01; stream version and projection position were both 2. Its source event ID was `bdffda73-9727-5172-9f5d-67fecdb44980`. |
| Read Finance journal and projection | The journal GET for that source event ID returned HTTP 200 with `interest-expense` +0.01 and `deposit-liability` -0.01. The Finance trial-balance GET returned HTTP 200 with `isCurrent=true`, projection position 3, target position 3, and balanced USD lines: deposit liability -125.51, interest expense +0.01, synthetic cash +125.50. It remained current after replay. |

## Event and durable-receipt evidence

In `accruals-demobank`, batch stream
`9e4ac9f9-4f03-59f6-a638-238b4bdd044e` contained six ordered events:
`accrual_batch_started`, `accrual_calculated`, `accrual_batch_completed`,
`accrual_posting_acknowledged`, `accrual_batch_posted`, and
`daily_accrual_completion_published`. The posting acknowledgement linked account
`1d348cee-f481-5dc8-b3a6-bc8eba25fa1b` to source event
`bdffda73-9727-5172-9f5d-67fecdb44980`.

The `accounts-demobank` account stream contained one `account_opened` and one
`account_accrual_posted` event. The latter records the same source event ID,
USD 0.01 amount, `InterestAccrued`, the 2026-10-30 business date, product/version
1, and the expected account-level operation key.

`finance-demobank` contained one `gl_journal_posted` event on stream
`bdffda73-9727-5172-9f5d-67fecdb44980`. Finance also persisted one
`DailyAccrualCompletionReceipt` for the product batch: run ID
`9e4ac9f9-4f03-59f6-a638-238b4bdd044e`, USD, product version 1,
`AccountsProcessed=1`, `TotalInterest=0.01`, `TotalFees=0`, and business date
2026-10-30.

## Replay and cleanup

The exact daily POST body and stable run key were submitted once more. It
returned HTTP 202 with the same run key. Before and after replay, counts were
unchanged: six batch events, two account-stream events, one Finance accrual
journal event, one Finance EOD audit event, and one daily completion receipt.
The stable-key replay did not add a duplicate account posting, journal, or
receipt. The Finance EOD POST itself was not replayed.

The tracked AppHost command was stopped normally after evidence capture. Final
checks found no AppHost/DCP processes, listeners on ports `18080–18087`,
containers, or Podman volumes. No unrelated process or container was stopped.

This run does not cover month-end capitalization/period close, as-of queries,
failure/recovery, the full authorization and cross-tenant matrix, or verified
CritterWatch operator navigation. Those checks and the overall E10-S2
“validate every walkthrough” checkbox remain open.
