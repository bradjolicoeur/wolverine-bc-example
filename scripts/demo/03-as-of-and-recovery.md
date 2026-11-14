# 03 — Recorded-time balance and controlled retry recovery

Use [the request file](03-as-of-and-recovery.http) with the VS Code REST Client.
This is a manual, response-gated walkthrough. Send one request at a time, inspect
it, and never use “Send All”. It demonstrates an account recorded-time query,
a controlled Finance EOD exception with a pending durable-work window during
Wolverine's normal retry cooldown, and a separate daily accrual with same-key replay. It
does not reset or purge data.

## Before sending

- Use one repository-owned Aspire AppHost only. Confirm ports `18080–18087` and
  `15888` are clear before starting; do not start a competing AppHost or test
  runtime. The visible-retry profile uses the normal `http` launch profile:

  ```sh
  PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
    DemoFaults__Enabled=true \
    DemoFaults__FirstRetryDelayMilliseconds=30000 \
    dotnet run --project src/CoreBanking.AppHost
  ```

  The AppHost must be in Development, as selected by the repository's `http`
  profile. Wait until Keycloak discovery and every `/health` endpoint return
  **200** before sending requests. This override only lengthens the first
  cooldown for the Development-only synthetic Finance exception; default retry
  delays and all non-demo exception policies remain unchanged. The control
  remains off unless `DemoFaults:Enabled=true` is explicitly supplied.
- Complete the [first-account walkthrough](01-open-account.md) and use its
  synthetic USD account. Recorded-time replay handles reference assignment and
  accrual events as well as opening, deposits, withdrawals, holds and lifecycle
  events. Ensure the baseline includes all existing history before depositing.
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
- Set `DEMO_RECOVERY_DATE` to an explicit `YYYY-MM-DD` business date within
  the account's published product terms. If new accrual posting evidence is
  desired, first verify in the documented read-only event inspection that this
  date's product batch key has not already completed. The Finance EOD fault is
  armed separately and does not target this daily-run key.
- Set a unique non-secret `DEMO_RUN_ID` for the required EOD and daily HTTP
  admission keys. The daily replay uses a fresh admission key with the same
  business payload; reusing the original admission key only replays the HTTP
  acceptance and does not exercise downstream business-key replay.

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

## Optional Development-only visible failure and recovery

This section is opt-in. `DemoFaults:Enabled` defaults to `false`, and the
Development-only routes require the AppHost's normal Development profile plus
an authorized `ops` token. No fault is armed until step 7. The
`DemoFaults:FirstRetryDelayMilliseconds=30000` setting exists only to leave
enough time for a presenter to observe one retry in CritterWatch; it changes
only the first cooldown for `DevelopmentDemoFaultException` in Finance.
Wolverine still owns the durable retry and automatically invokes the same
message after that bounded cooldown. Do not use manual replay, discard, pause,
or other operator actions.

Steps 6–12 use the existing Finance one-shot EOD fault on the durable
`finance.eod` RabbitMQ listener:

1. Read `GET /api/dev/faults/eod` with the ops token. Require
   `Enabled=true`, `Armed=false`, and the expected initial
   `InjectedCount`.
2. Separately send `POST /api/dev/faults/eod`; require **202**, then read the
   state and require `Armed=true`. The next EOD request for the authenticated
   tenant consumes this one-shot fault.
3. Send `POST /api/ops/eod` once with `{"tenantId":"demobank"}`. Require **202**
   and capture its `jobId`. This creates an EOD audit operation; it does not
   trigger Accruals or post an account transaction.
4. Read the fault state with a bounded gate (at most **10 reads or 60 seconds**).
   Require `Armed=false` and `InjectedCount` advanced exactly once. This proves
   fault consumption, not completion.
5. Before the 30-second retry cooldown ends, open CritterWatch **Durability**.
   Compare the `finance-demobank` database row with its baseline: during this
   run, Inbox increased from 0 to 1 while Dead Letters stayed at 0 and health
   remained Healthy. The same job's `404` shows its result is not yet available.
   Capture this as a **pending inbox** view, not as a visible error, retry
   classification, or DLQ. CritterWatch **Messaging Explorer** did not populate
   the Finance `EndOfDayRunRequested` exception-rate metric during this run;
   do not require or claim `Exc/hr > 0`. The fault counter and job result
   correlate the controlled operation, but the dashboard exposes only an
   aggregate inbox count, not the envelope ID or per-envelope retry status.
   Do not inspect or act on any unrelated dead letter.
6. Wait for the same job GET to return **200** within at most **10 reads or 60
   seconds**. Require the same `jobId`; this is successful automatic recovery
   through Wolverine's normal retry policy. Capture the recovered view. The
   observed Finance inbox returned to 0, Handled advanced from 2 to 3, and Dead
   Letters remained 0. The EOD record proves one audit event only, not the
   separate accrual/GL flow.

After recovery, run the Accruals daily operation separately with the explicit
date, timezone, calculation version 1, and stable key
`demobank:{DEMO_RECOVERY_DATE}:Daily:calc-v1`. Require the initial **202**
acknowledgement, then use bounded reads (each at most **10 reads or 60 seconds**)
for the account transaction, Finance journal, and Finance
`GET /api/finance/trial-balance`. Require one matching interest transaction,
the corresponding balanced journal, and `isCurrent=true`; compare
`projectionPosition` with `projectionTargetPosition`, not `eventStorePosition`.

After those completion gates, the request file deliberately sends the same
completed daily run key once more. This is a stable-key idempotency check, not
a retry for an uncertain client request: keep the exact business date,
timezone, run key, and calculation version. Require the same **202**
acknowledgement, then re-read the account transaction, journal, and trial
balance. The account must still expose one matching transaction with the same
`sourceEventId`; the Finance journal must remain balanced and the trial balance
current. A `202` alone does not prove replay completion, so use the read-only
event/inbox inspection below to compare event counts and confirm handled
durable messages.

For a new account accrual, the recovery date must be eligible for its immutable
product terms and its product batch key must not already have completed. The
daily route has no batch-status GET. Use the read-only synthetic-data event
inspection and stable identifiers described in
[E8 retry/fault validation](../../docs/validation/e8-critterwatch.md#stable-identities-and-observability-boundaries)
and [E8 fault controls](../../docs/validation/e8-critterwatch.md#fault-controls-and-deterministic-retry)
to inspect batch, retry/error, account, and journal evidence; do not invoke
CritterWatch replay/discard actions. Manual daily-run processing is durable
local work, not the `accruals.account-events` Rabbit listener.

Stop on unexpected **400/401/403/409**, **5xx**, a tenant/date/run-key mismatch,
an `Enabled=false` or already-armed switch, or any exhausted read gate. Do not
re-arm, change the stable key to force a new attempt, replay the EOD POST, or
infer completion from queue state alone. The fault is synthetic and
Development-only; do not modify retry policies for real failure classes.

## Capability limits and validation status

The account balance endpoint implements recorded-time replay, but it is not a
general event-browser API: an account stream containing an event type not
handled by the endpoint's replay switch cannot be used for this walkthrough.
The daily-run endpoint acknowledges
enqueueing only; there is no public HTTP batch-status, event-history, or queue
replay route. E8 documents the verified test behavior and the available
read-only inspection surfaces, including limits on live consumer visibility.
The daily command's incoming-envelope `attempts` field is not a reliable public
retry counter for this local workflow; use the one-shot fault state plus the
resulting batch/account/Finance evidence to establish recovery, and do not
claim a numeric retry-attempt count unless a separate supported counter is
available.

The prior recorded-time and fast Accruals retry evidence is in the
[`E10 report`](../../docs/validation/e10-as-of-and-recovery-walkthrough.md).
The controlled Finance retry window, what CritterWatch did and did not show,
and its per-operation results are recorded in the
[`E14 report`](../../docs/validation/e14-visible-recovery-demo.md).

### Supported keyless exception/recovery detail (E14 continuation)

For an actual exception view, the bounded continuation used the existing
60-second maximum cooldown (`DemoFaults__FirstRetryDelayMilliseconds=60000`),
not repeated faults. Submit and arm only once. The failed handler activity
lasted through the cooldown: its completed Error hop appeared after recovery,
not immediately when the fault was consumed.

After the same job GET returns 200, open CritterWatch Conversations, refresh,
and identify the Finance `EndOfDayRunRequested` conversation for this
operation's time and correlation. The native **When** view may compact it to
`handled` with a retry glyph; the summary's `hasFailure` may be false.
Use the supported read-only endpoints for precise evidence:

```text
GET http://localhost:18083/api/critterwatch/conversations/recent
GET http://localhost:18083/api/critterwatch/conversations/{conversationId}
```

Require one hop with `status=Error` and
`statusDescription=DevelopmentDemoFaultException`, then a later `status=Ok`
hop with the **same messageId and handlerType**. Correlate the exact job's
event stream correlation privately through the documented read-only event
inspection, rather than selecting an unrelated error. E14 retains a safe
job/conversation/envelope/event extract and a screenshot of the actual API
response. Never copy full envelope bodies or authorization values.

This is a historical error/recovery view, not a live pre-recovery native
badge. Do not wait endlessly for `Exc/hr`: it stayed blank during 120 seconds
of observations despite advancing telemetry timestamps. No metric, security,
or retry policy was changed to manufacture a metric.
