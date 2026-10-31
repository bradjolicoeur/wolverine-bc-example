# 03 — Recorded-time balance and bounded retry recovery

Use [the request file](03-as-of-and-recovery.http) with the VS Code REST Client.
This is a manual, response-gated walkthrough. Send one request at a time, inspect
it, and never use “Send All”. It demonstrates a real account recorded-time query
and, optionally, the existing Development-only Accruals retry control. It does
not start an AppHost, test host, or service, and it does not clean up data.

## Before sending

- Use the already-running local AppHost and the
  [README readiness guidance](../../README.md#prerequisites-and-run). Do not
  start a competing AppHost, reset shared resources, restart services, purge
  queues, or run tests.
- Complete the [first-account walkthrough](01-open-account.md) and use its
  freshly opened synthetic USD account before any accrual has been posted to
  that account. The as-of replay currently handles account opening, deposits,
  withdrawals, holds, and lifecycle events; it does not handle
  `AccountAccrualPosted`. Do not select an account whose stream already contains
  accrual events for this query.
- Supply short-lived local tokens as inherited process environment variables:
  `DEMO_TELLER_TOKEN`, `DEMO_OPS_TOKEN`, and `DEMO_AUDITOR_TOKEN`. The requests
  never fetch or print token responses. Obtain them through a private,
  credential-aware flow; never put tokens/passwords in this file, shell history,
  arguments, `.http` environment files, committed settings, request exports,
  logs, or screenshots. Remove them from the environment after use.
- Set `DEMO_ACCOUNT_ID` to the fresh account GUID. Set `DEMO_AS_OF_TIMESTAMP` to
  an ISO-8601 UTC timestamp ending in `Z`, immediately before the one-time
  deposit. First send steps 1–2: the boundary must include the account's full
  existing history, demonstrated by matching the balance and the as-of
  `EventWatermark` to the current projection's `ProjectionPosition`. If not,
  stop before posting. The current projection can lag, so step 1 has a bounded
  gate of at most **10 reads or 60 elapsed seconds**, whichever comes first.
- Set `DEMO_AS_OF_DEPOSIT_KEY` to a new 1–128 printable ASCII idempotency key.
  Keep the request body and key unchanged if recovering an interrupted client
  request. A changed body with the same key returns **409**. The account must
  have published product terms that allow deposits; the fixed demo business
  date is `2026-10-28`.
- For the optional retry section, set `DEMO_RECOVERY_DATE` to an explicit
  `YYYY-MM-DD` business date within the account's published product terms. If
  new accrual posting evidence is desired, first verify in the documented
  read-only event inspection that this date's product batch key has not already
  completed. Use this same date for both the arm and daily-run requests.

The as-of boundary is persisted event `Timestamp` (recorded time). The
`businessDate` and `OccurredAt` values in account events are separate business
time. `/balance?asOfTimestamp=` does not accept a business date; a date used
for product-term eligibility or accrual selection is not a recorded-time
historical balance query. The endpoint echoes `AsOfEventTimestamp` and returns
the last included event timestamp, business fields, and event watermark.

## Recorded-time request and response gates

| Step | Request and expected evidence |
| --- | --- |
| 1–2: Baseline | `GET /api/accounts/{accountId}/balance` and the same route with `?asOfTimestamp={timestamp}` use the teller token. The current projection may briefly be **404**; allow at most **10 reads or 60 elapsed seconds** for this gate. Require **200** from both. The pre-deposit as-of balance must match the current balance, and its `EventWatermark` must match the current projection's `ProjectionPosition`. This verifies that the chosen boundary includes the existing account history. Stop if not. |
| 3: One synthetic fact | Submit `POST /api/accounts/{accountId}/deposits` once with **1.00 USD**, the fixed business date, and the fresh `Idempotency-Key`. Require **200**. Do not retry with a different key or altered body. |
| 4: Same recorded-time cutoff | Repeat the as-of GET with the exact same timestamp. Require **200** with the same balance and `EventWatermark` as step 2. The deposit was recorded after the cutoff, even though its business date is explicit. |
| 5: Current projection | Read the non-as-of balance with a bounded gate: at most **10 reads or 60 elapsed seconds**, whichever comes first, including the initial request. Require the current balance to increase by **1.00** and `ProjectionPosition` to advance. This is the projection-level contrast with step 4. |

The query replays the stream by persisted timestamp and event version. It is not
a projection snapshot frozen at an arbitrary business date. A system clock
discrepancy, concurrent servicing, stale projection, unsupported account event,
or a boundary that fails the step 2 check invalidates the comparison; stop
rather than infer a historical amount.

## Optional Development-only failure and recovery

This section is deliberately opt-in. `DemoFaults:Enabled` defaults to `false`.
The routes are mapped only if the AppHost runs in Development with that setting
explicitly enabled; each service independently enforces Development. An
authorized `ops` token is required. Do not change the setting or arm a fault
unless a local operator explicitly intends this demonstration. No fault is
armed by these files unless the presenter sends step 7.

Steps 6–10 use the already-existing Accruals control:

1. Read `GET /api/dev/faults/accruals/daily`; require `Enabled=true` and
   `Armed=false`.
2. Separately send the ops-authorized
   `POST /api/dev/faults/accruals/daily` with the exact business date. Require
   **202** and then verify **200**, `Armed=true`. The arm targets the next
   matching daily key, `demobank:{DEMO_RECOVERY_DATE}:Daily:calc-v1`; it is
   one-shot and cannot be re-armed while active.
3. Send `POST /api/tenants/demobank/accruals/daily` **once** with the same
   recovery date, `America/New_York`, calculation version 1, and that exact
   stable run key. Require **202** (`queued`). The fault is consumed before a
   business write; Wolverine retries the same durable message with its bounded
   cooldown policy (50, 200, and 500 ms) and then moves an exhausted failure to
   durable error storage. Do not manually repost to cause recovery.
4. Poll the ops-only fault-state GET with one bounded gate: at most **10 reads
   or 60 seconds**, whichever comes first. Require `Armed=false` and
   `InjectedCount` increased by one. This proves that the fault fired once; it
   does **not** prove that the retry completed.
5. Use bounded gates (each at most **10 reads or 60 seconds**) to inspect the
   account transaction for the same stable run key/date, then its Finance
   journal by `sourceEventId`, and finally Finance `GET
   /api/finance/trial-balance`. Require the expected account transaction, one
   balanced journal, and `isCurrent=true`; compare Finance
   `projectionPosition` with `projectionTargetPosition`, not
   `eventStorePosition`.

After those completion gates pass, steps 14–17 deliberately submit the same
completed daily run key once more. This is a stable-key idempotency check, not a
retry for an uncertain client request: keep the exact business date, timezone,
run key, and calculation version. Require the same `202` acknowledgement, then
re-read the account transaction, journal, and trial balance. The account must
still expose one matching transaction with the same `sourceEventId`; the
Finance journal must remain balanced and the trial balance current. A `202`
alone does not prove the replay finished, so use the read-only event/inbox
inspection below to compare event counts and confirm handled durable messages.

For a new account accrual, the recovery date must be eligible for its immutable
product terms and its product batch key must not already have completed. The
daily route has no batch-status GET. Use the read-only synthetic-data event
inspection and stable identifiers described in
[E8 retry/fault validation](../../docs/validation/e8-critterwatch.md#stable-identities-and-observability-boundaries)
and [E8 fault controls](../../docs/validation/e8-critterwatch.md#fault-controls-and-deterministic-retry)
to inspect batch, retry/error, account, and journal evidence; do not invoke
CritterWatch replay/discard actions. Manual daily-run processing is durable
local work, not the `accruals.account-events` Rabbit listener.

If the selected date's stable product batch already completed, the same key is a
logical replay and should not duplicate Account/GL effects. It can demonstrate
one fault consumption followed by the same message's retry, but it will not
create a new accrual for an account added after the original batch. Inspect the
existing evidence and choose an eligible, unused date before arming if new
posting evidence is needed. A `202`, consumed fault, or empty queue alone is not
completion evidence.

Stop on unexpected **400/401/403/409**, **5xx**, a tenant/date/run-key mismatch,
an `Enabled=false` or already-armed switch, or any exhausted read gate. Do not
re-arm, change the stable key to force a new attempt, add an automatic loop,
or infer recovery from queue state alone. No cleanup or purge is provided.

## Capability limits and validation status

The account balance endpoint implements recorded-time replay, but it is not a
general event-browser API: an account stream containing an event type not
handled by the endpoint's replay switch (including `AccountAccrualPosted`)
cannot be used for this walkthrough. The daily-run endpoint acknowledges
enqueueing only; there is no public HTTP batch-status, event-history, or queue
replay route. E8 documents the verified test behavior and the available
read-only inspection surfaces, including limits on live consumer visibility.
The daily command's incoming-envelope `attempts` field is not a reliable public
retry counter for this local workflow; use the one-shot fault state plus the
resulting batch/account/Finance evidence to establish recovery, and do not
claim a numeric retry-attempt count unless a separate supported counter is
available.

The full direct-runtime results and remaining limits are recorded in
[`e10-as-of-and-recovery-walkthrough`](../../docs/validation/e10-as-of-and-recovery-walkthrough.md).
