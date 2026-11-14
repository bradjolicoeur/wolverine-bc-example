# 02 — Finance EOD acceptance and Accruals daily run

Use [the request file](02-end-of-day.http) with the VS Code REST Client
extension. This is a **manual, response-gated walkthrough**, not an unattended
runner: send one request at a time, inspect it, and never use “Send All”.
It keeps two distinct operations separate:

1. Finance accepts a human-initiated EOD job and records its audit event.
2. Accruals separately queues an explicit-date daily accrual; its batch,
   account posting, Finance journal, and Finance projection provide completion
   evidence.

Finance `POST /api/ops/eod` does **not** orchestrate Accruals and does not
provide a multi-stage completion status.

## Before sending

- For the account prerequisite, complete the [first-account walkthrough](01-open-account.md)
  or use an existing synthetic `demobank` account with a published, accrual-
  eligible product. Set `DEMO_ACCOUNT_ID` to that account's GUID. The first
  walkthrough opens with USD 125.50, but that is a **pre-existing opening
  balance**, not a balance created by this walkthrough. Prior scheduled or
  manual activity may already have changed the account balance and version.
- Use the already-running local AppHost and the
  [README readiness guidance](../../README.md#prerequisites-and-run). Do not
  start a competing AppHost, reset shared resources, restart services, or purge
  queues.
- Provide separate, short-lived `demobank` teller, ops, and auditor tokens as
  inherited process environment variables: `DEMO_TELLER_TOKEN`,
  `DEMO_OPS_TOKEN`, and `DEMO_AUDITOR_TOKEN`. The requests use teller to read
  account transactions, ops to submit/read Finance and Accruals work, and
  auditor to read the trial balance. Create tokens only through a private
  credential-aware flow that does not print or save token responses. Never put
  tokens or passwords in this file, shell history, arguments, `.http`
  environment files, committed settings, request exports, logs, or screenshots.
- After step 4, set the non-secret `DEMO_ACCRUAL_SOURCE_EVENT_ID` from the
  matching account transaction's `sourceEventId`. Keep this GUID private to
  the local process environment; do not save it in this file. Remove the
  credentials from the environment after use.
- Set a unique non-secret `DEMO_RUN_ID` for HTTP admission keys. Each process
  POST requires one 1–128 character printable non-space ASCII `Idempotency-Key`.
  The same admission key and payload return the original 202 without publishing
  another root command; a different payload conflicts. A fresh admission key
  is needed to exercise a downstream business-key replay.

The tenant and business date are deliberately fixed to `demobank` and
`2026-10-30` (`America/New_York`, calculation version 1). This example date is
the preceding business date: the validation AppHost starts on 2026-10-31 after
the configured daily schedule's 17:00 New York occurrence for October 30. The
recurring schedule does not backfill missed occurrences, so this avoids
colliding with an automatic run during the validation; stop the AppHost before
the October 31 17:00 scheduled occurrence. The root daily run key is
`demobank:2026-10-30:Daily:calc-v1`; keep it unchanged for a replay. Accruals
fans this out to per-product/version/currency batch streams whose keys append
`:product-<product-guid>:v1:currency-USD`. The account interest operation key
also includes `:account-<account-guid>:interest`. The endpoint accepts only the
root stable key shown; do not submit a different key for this tenant/date.

## Requests and response gates

| Step | Request and expected evidence |
| --- | --- |
| 1–2: Finance EOD acceptance | Submit the Finance endpoint **once** with the `ops` token, a fresh admission key, and `{"tenantId":"demobank"}`. Expect **202** with a generated `jobId`. Step 2 polls `GET /api/ops/eod/{jobId}` with the same `ops` token; **404** may precede **200**. The resulting record confirms `EndOfDayRunStarted` was committed and identifies the service actor and initiating ops user. This records acceptance only; it is not Accruals completion. Never repeat step 1 to poll: a fresh admission key creates a separate job. |
| 3: Accruals daily request | Separately send the fixed-date payload with the `ops` token. Expect **202** and `{runKey, status:"queued"}`. This is an enqueue acknowledgement, not completion. The daily business key and the separate HTTP admission key serve different purposes; neither substitutes for the EOD job's own admission key. |
| 4: Account projection | With the `teller` token, read `GET /api/accounts/{accountId}/transactions`. Find the transaction whose `operationKey` matches the exact account-interest pattern above and whose `businessDate` is `2026-10-30`; capture its `sourceEventId` for step 5. A changed total balance is not the acceptance test: compare this dated transaction and its source event, not the pre-existing opening balance. |
| 5: Finance GL journal | With the `ops` token, read `/diagnostics/tenants/demobank/journals/{sourceEventId}`. **404** may precede **200** while the account accrual fact reaches Finance. The returned journal is keyed by the same `sourceEventId` and must have balanced interest-expense and deposit-liability lines for that account/currency. Do not assume a fixed amount if earlier account activity changed the basis. |
| 6: Finance trial balance | With the `auditor` token, read `GET /api/finance/trial-balance`. Require **200** with `isCurrent=true`; inspect `projectionPosition >= projectionTargetPosition` and balanced lines per currency. `projectionTargetPosition` is the latest GL-journal event position. Do **not** compare `projectionPosition` to `eventStorePosition`, which can include unrelated Finance events such as EOD audit records. |

Each GET gate is manual: allow at most **10 reads or 60 elapsed seconds,
whichever comes first**, including the initial request. Stop as soon as the
expected state appears. Stop and investigate on unexpected **400/401/403/409**,
**5xx**, a mismatched tenant/run key, or an exhausted gate. Do not add a loop,
blind sleep, retry the POST, or infer completion from an empty queue.

## Event-store completion evidence

The daily Accruals route has no batch-status GET. Use the read-only, synthetic-
data event inspection surface documented in
[E8 validation](../../docs/validation/e8-critterwatch.md#stable-identities-and-observability-boundaries)
to inspect the tenant-local streams; do not use CritterWatch replay/discard
actions. The exact keys and event names to verify are:

- In `accruals-demobank`, the product batch stream for the root run key has
  `AccrualBatchStarted`, `AccrualBatchCompleted`, and, after all calculated
  postings are acknowledged, `AccrualBatchPosted` and
  `DailyAccrualCompletionPublished`. For each calculated result, verify its
  `AccrualPostingAcknowledged` using that result's `SourceEventId`.
- In `accounts-demobank`, the account stream has the corresponding
  `AccountAccrualPosted` event with business date `2026-10-30`, account id,
  operation key, and source event id. The projected transaction from step 4
  is an API-level freshness check for this account event.
- In `finance-demobank`, the journal stream id equals the account accrual's
  source event id and contains one balanced `GLJournalPosted`. The journal
  diagnostic and current trial-balance response in steps 5–6 verify the
  Finance-owned journal and asynchronous projection, respectively.

For a first run, these events may arrive asynchronously. A previously completed
scheduled run for the same tenant/date uses the same stable identity: inspect
its existing evidence rather than trying another key. If a batch stream,
transaction, journal, or current trial balance is still absent after its
bounded gate, stop; a `202` alone proves none of them.

This walkthrough does **not** cover month-end capitalization or period close:
Finance close requires prerequisite daily and month-end completion receipts
and a fresh balanced trial balance. It also does not cover recorded-time/as-of
queries, failure/recovery, reset/clean-start validation, the complete
role/cross-bank authorization matrix, or verified CritterWatch navigation.
