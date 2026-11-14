# E10-S2 recorded-time and recovery walkthrough

**Validated:** 2026-10-31 (America/New_York)

**Result:** Passed the direct HTTP recorded-time comparison, one-shot
Development-only Accruals failure/retry path, and stable-key replay without
duplicate account or Finance effects. This validates only
[`03-as-of-and-recovery`](../../scripts/demo/03-as-of-and-recovery.md). It does
not close E10-S2's “validate every walkthrough” acceptance item.

**Current projection expectation (2026-11-14):** The evidence below predates
the current account-opening flow, which appends an
`AccountDisplayReferenceAssigned` event after `AccountOpened`. Fresh account
streams have version 2 after opening, and the balance projection tracks that
reference-only event without changing the balance or adding a transaction.
Recorded-time replay also supports account reference assignments and accrual
postings; the historical watermarks below describe only the run recorded then.

## Runtime and data provenance

Before startup, ports `18080–18087` had no listeners, `podman ps -a` and
`podman volume ls` were empty, and no AppHost/DCP process was active. The
documented Podman environment and default `http` launch profile were used with
`dotnet run --project src/CoreBanking.AppHost`; `DemoFaults__Enabled=true` was
set only for this owned Development run. The AppHost process started at
13:58:13 EDT. Keycloak discovery and Accounts, Finance, Party, Products, and
Accruals health endpoints returned HTTP 200 after three seconds.

This was a fresh AppHost and fresh session-lifetime stores, not a reset of
existing data: the initial container and volume inventory was empty, and no
volume/data deletion was performed. Requests went directly to the local HTTP
service ports. No test host or Aspire integration-test proxy was used.

Short-lived tokens were acquired in memory from the checked-in disposable
`demobank` fixture. The `teller`, `ops`, and `auditor` token claims were checked
for `tenant_id=demobank`, audience `core-banking-api`, and their expected role.
Token responses, passwords, bearer headers, connection strings, and serialized
message payloads were not printed or persisted. Read-only event and inbox
queries used the validation-owned PostgreSQL container without exposing its
credentials.

## Synthetic prerequisite and recorded-time evidence

| Step | Direct result |
| --- | --- |
| Register Party and wait for onboarding | Party registration returned HTTP 201: `5f4631ee-aaa4-45ff-be6f-700914c6a96a`; onboarding case `7747e40b-6baf-499f-a065-144ae2595cee`. The first status read was HTTP 404; the next was HTTP 200, `Eligible` / `SYNTHETIC_APPROVED`, version 2, position 4. |
| Draft, define, publish product | Product `c65e08c8-7afa-84e0-bdc1-ee7226b7a888`. Draft and aggregate read returned HTTP 201 / 200; version 1 terms returned HTTP 201 and publication HTTP 200. Catalog returned HTTP 200 with published, non-retired USD terms, effective 2026-01-01, annual rate 0.025, `Actual365`, `ToEven`, and zero monthly fee. |
| Open a fresh account | `POST /api/accounts` returned HTTP 201 for account `150b63c9-95c3-53c9-914b-f89d83a45731`, USD 125.50, business date 2026-10-28. The account stream initially contained exactly one `account_opened` event. |
| Baseline and as-of boundary | Current balance returned HTTP 200: USD 125.50, projection position 1. The persisted opening event's recorded `Timestamp` was **2026-10-31T18:02:26.506951Z**; its business date was **2026-10-28**. The as-of request used **2026-10-31T18:02:28.506951Z** and returned HTTP 200, balance 125.50, `EventWatermark=1`, matching `ProjectionPosition=1`; `LastIncludedEventTimestamp` was the opening event's recorded timestamp. |
| Post one deposit after the cutoff | `POST /api/accounts/{id}/deposits` returned HTTP 200 for USD 1.00 with business date 2026-10-28. The appended `account_deposit_posted` event's recorded `Timestamp` was **2026-10-31T18:03:14.261482Z**, after the cutoff. Repeating the same as-of GET returned HTTP 200 with unchanged USD 125.50 and watermark 1. The current projection then returned HTTP 200 with USD 126.50 and position 2. |

This directly distinguishes Marten's persisted event timestamp from the
event's business date: the 2026-10-28 effective date did not make the deposit
part of the 2026-10-31T18:02:28Z recorded-time snapshot.

## One-shot fault, recovery, and stable-key replay

The explicit recovery date was **2026-10-30**, before the configured 2026-10-31
17:00 New York daily schedule. Its exact product batch key had no existing
events before the run. Baseline event counts were two in the account stream,
one opening Finance journal event, and zero Accruals tenant events.

| Gate | Direct result |
| --- | --- |
| Development fault switch | Ops-authorized GET returned HTTP 200 with `Enabled=true`, `Armed=false`, `InjectedCount=0`. The separate arm POST returned HTTP 202; the following GET returned HTTP 200 with `Armed=true`. |
| Daily run and injected failure | The one POST for `demobank:2026-10-30:Daily:calc-v1` returned HTTP 202 / `queued`. The bounded state gate observed `Armed=false` and `InjectedCount` advance exactly once, 0→1. The development handler consumes this one-shot fault and throws before business writes. |
| Account accrual and Finance journal | The account transactions endpoint returned HTTP 200 with one matching 2026-10-30 interest transaction, USD 0.01, source event `c531af82-e24f-59d2-aa4a-78eb89b9c4cc`. The corresponding Finance journal GET returned HTTP 200 with `interest-expense` +0.01 and `deposit-liability` -0.01, balanced to zero. |
| Finance projection | Trial balance returned HTTP 200, `isCurrent=true`, projection position 3 / target 3. USD lines were deposit liability -126.51, interest expense +0.01, synthetic cash +126.50; their sum was zero. |
| Stable-key replay | After the completion gates, one identical daily POST returned HTTP 202 with the same stable key. Read-only inbox inspection showed both `StartDailyAccrual` invocations for that key as `Handled`. The account transaction endpoint still showed exactly one matching interest transaction with the same source event; the same journal remained balanced and the trial balance current. |

Read-only event-store evidence after recovery showed:

- In `accruals-demobank`, batch stream
  `3bc6e0de-a48f-57c7-b113-291a13983fd0` had six ordered events:
  `accrual_batch_started`, `accrual_calculated`,
  `accrual_batch_completed`, `accrual_posting_acknowledged`,
  `accrual_batch_posted`, and `daily_accrual_completion_published`.
- In `accounts-demobank`, account stream
  `150b63c9-95c3-53c9-914b-f89d83a45731` had exactly three events:
  `account_opened`, `account_deposit_posted`, and
  `account_accrual_posted`.
- In `finance-demobank`, source stream
  `c531af82-e24f-59d2-aa4a-78eb89b9c4cc` had exactly one
  `gl_journal_posted` event.
- After the replay, counts remained unchanged: six Accruals tenant events,
  three events in the account stream, and one Finance source-journal event.
  The matching Accruals dead-letter count was zero.

The durable incoming table's `attempts` field was zero for the handled local
messages and does not expose a useful inline retry-attempt count for this
workflow. The evidence establishes one injected pre-write failure followed by
successful completion under the configured cooldown retry policy, but does not
claim an exact number of internal attempts. The replay is separately visible
as a second handled `StartDailyAccrual` invocation with unchanged business
event counts.

## Cleanup, deviations, and remaining limits

The AppHost was stopped with SIGINT to its exact validation-owned AppHost PID
after evidence capture. After Aspire cleanup settled, no AppHost/DCP process,
listener on ports `18080–18087`, Podman container, or Podman volume remained.
No unrelated service was stopped, no reset/purge was performed, and no
CritterWatch operator action was used.

An initial in-memory validation driver stopped after account opening because
its timestamp parser did not accept PostgreSQL's short `+00` offset format.
No deposit or recovery request had been sent at that point. The parser was
corrected and validation continued against that same single fresh account;
this was a validation-helper issue, not an application failure.

No in-flight service-restart recovery was attempted or claimed. The
`04-sign-in-and-authorization` and `05-month-end-close` walkthroughs, full
role/tenant matrix, and CritterWatch navigation remain unvalidated. Therefore
the overall E10-S2 **“validate every walkthrough”** checkbox remains open.
