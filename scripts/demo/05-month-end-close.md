# 05 — Month-end capitalization and Finance close

Use [the request file](05-month-end-close.http) with the VS Code REST Client
extension. This is a **manual, response-gated walkthrough**, not an unattended
runner: send one request at a time, inspect it, and never use “Send All”.
The sequence separately queues daily accrual, month-end capitalization, and
Finance close; each **202 Accepted** response confirms queueing only.

## Before sending

- Use the already-running local AppHost and the
  [README readiness guidance](../../README.md#prerequisites-and-run). The
  capitalization trigger exists only in the Accruals `Development` environment.
  Do not start a competing AppHost, reset shared resources, restart services,
  or purge queues. The direct-runtime validation and cleanup evidence is in the
  [E10 month-end report](../../docs/validation/e10-month-end-walkthrough.md).
- Set short-lived `demobank` ops, teller, and auditor tokens privately as
  `DEMO_DEMOBANK_OPS_TOKEN`, `DEMO_DEMOBANK_TELLER_TOKEN`, and
  `DEMO_DEMOBANK_AUDITOR_TOKEN`. Obtain tokens only through a private,
  credential-aware flow that does not print or save token responses. Never put
  tokens or passwords in this file, shell history, arguments, `.http`
  environment files, committed settings, request exports, logs, or screenshots.
  Remove credentials from the environment after use.
- Have the target business date's `demobank` accounts and their published,
  accrual-eligible products in place before sending step 1. The optional
  account transaction checks use `DEMO_USD_ACCOUNT_ID`, `DEMO_CAD_ACCOUNT_ID`,
  and `DEMO_EUR_ACCOUNT_ID`; set only IDs for existing accounts. The script
  does not create products or accounts. See the [open-account walkthrough](01-open-account.md)
  for synthetic setup; ensure the account business dates, product terms, and
  run date are compatible before starting accrual work.
- The optional statement request in step 9 additionally requires
  `DEMO_USD_PRODUCT_ID` and `DEMO_USD_PRODUCT_VERSION` for the same USD account.
  Use the Ops identity to issue only after the closed-period and fresh,
  balanced-trial-balance gates; statement issuance is not a portal operation.
- Set a unique non-secret `DEMO_RUN_ID` for the required HTTP admission keys.
  The replay uses a fresh admission key with the same business payload so that
  a new durable command exercises the downstream stable business key. Reusing
  the original admission key only returns the original HTTP acceptance.
- The example date is **2026-09-30**, a completed month-end in
  `America/New_York` as of this walkthrough. The trigger rejects a missing,
  non-month-end, or future business date. Its stable root run key is
  `demobank:2026-09-30:MonthEnd:calc-v1`; the daily prerequisite key is
  `demobank:2026-09-30:Daily:calc-v1`. Keep each request body and date unchanged
  for a logical replay. If the daily key has already completed, inspect its
  receipts before replaying: replay does not add accounts or recalculate facts.
- This script closes a **one-day accounting period ending on month-end**
  (`periodStart == periodEnd`) to match the verified integration scenario. For
  a period spanning multiple dates, Finance requires daily completion receipts
  for every date and each product/version/currency opened by that date. A single
  daily request cannot satisfy a multi-day period. Configure and verify all
  daily runs before attempting a longer close.

## Requests and completion gates

1. **Daily accrual prerequisite.** Send step 1 once with the `ops` token. Expect
   **202** and `status:"queued"`. Wait until Finance has persisted a daily
   completion receipt for every expected product/version/currency on the
   business date and the associated Finance journals exist. A `202` alone is
   not completion. Step 2 is an optional account-projection check; inspect the
   dated `InterestAccrued` transaction where the account earned positive
   interest. For the available event and journal checks, use the read-only
   synthetic-data inspection surface in
   [E8 validation](../../docs/validation/e8-critterwatch.md#stable-identities-and-observability-boundaries)
   and the gates in [EOD walkthrough](02-end-of-day.md).
2. **Month-end capitalization.** Send step 3 with the `ops` token. It is an
   explicit-date, Development-only operations request. Expect **202** and a
   response containing `periodId`, `runKey`, `businessDate`, and
   `status:"queued"`. Do not infer completion from that response.
3. **Account and Finance completion.** Wait for the Accruals batch stream whose
   ID is the returned `periodId`: it should contain `CapitalizationRequested`
   for eligible accounts, `CapitalizationApplied` acknowledgements, and one
   `PeriodCapitalizationCompletionPublished`. Accounts with positive
   outstanding accrued interest receive `AccountAccrualPosted` with accrual type
   `InterestCapitalized`; the account transaction projection exposes the same
   business date and amount. Finance must persist one
   `PeriodCapitalizationCompletionReceipt` for each expected currency (USD, CAD,
   EUR), all with the same returned `periodId` and business date. A currency
   with no eligible account still receives an empty completion receipt; it does
   not imply an account was capitalized. Step 4 is an optional, bounded account
   projection check. There is no public receipt-status endpoint, so use the
   read-only E8 inspection surface to verify receipts before attempting close.
4. **Stable-key replay.** After verifying the first run's receipts and
   capitalization events, send the identical month-end request once. Require
   **202** with the same `periodId` and `runKey`; verify the new durable
   `RunPeriodCapitalization` and `DispatchCapitalizationBatch` inbox records are
   `Handled`, while batch/account/journal event counts and the three receipts
   remain unchanged. Do not use a changed date to simulate replay.
5. **Fresh trial balance before close.** Step 5 is an auditor read. Require
   `isCurrent:true`, `projectionPosition >= projectionTargetPosition`, and
   balances summing to zero within each currency. Do not compare the projection
   position to `eventStorePosition`; unrelated Finance events may advance it.
6. **Queue close and verify completion.** Send step 6 only after all daily and
   capitalization receipt gates and the fresh balanced projection have passed.
   The request closes the one-day period ending on `businessDate`; expect **202**
   with the same `periodId` and `status:"queued"`. A 404 from step 7 may precede
   **200** while Finance handles the close. The closed response includes
   `periodStart`, `periodEnd`, `eventWatermark`, and `trialBalanceWatermark`;
   require the period dates to match and the trial-balance watermark to be at
   least the event watermark. Recheck the trial balance with step 8.
7. **Optionally issue and review a statement.** Only after step 7 returned the
   closed period and step 8 is current and balanced, Ops may send step 9 once
   with the known same-tenant USD account, product/version and a new statement
   ID. Finance returns **202** when it queues issuance; this is not proof the
   statement is ready, and the request must not be retried to poll. Sign in
   separately to the staff portal as an `auditor`, select **Review the
   statement and Finance evidence**, and enter the known Account ID and
   Statement ID. Allow at most 10 reads or 60 seconds for the statement
   projection; require the Finance API result to match the tenant, account,
   period and revision and report `isFresh:true`. The portal has no statement
   list/search or issuance operation. See the [E16 portal statement report](../../docs/validation/e16-portal-statement.md)
   for a successful end-to-end observation.

Use a bounded manual gate of at most **10 reads or 60 elapsed seconds,
whichever comes first**. Stop on unexpected **400/401/403/409**, **5xx**, a
mismatched tenant/run key, or an exhausted gate. Do not retry the close POST to
poll it. The close handler requires all daily and capitalization receipts,
projection progress through the latest GL journal, and a balanced trial
balance; it can reject an early or incomplete close asynchronously.

## Verification boundary

Direct HTTP revalidation on **2026-11-14** passed the September 30 daily run,
month-end capitalization, downstream stable-key replay, and one-day Finance
close on a fresh validation-owned AppHost. USD/CAD/EUR each accrued and
capitalized **1.00**, with three daily and three capitalization receipts.
After the replay's exact new inbox IDs were `Handled`, batch/account/journal
events and receipts were unchanged. Close watermarks were **7/7**; the final
trial balance was current at **8**, target **7**, and zero-sum per currency.
Optional statement issuance was not rerun.

The manual walkthrough was directly run against a validation-owned AppHost.
See the [E10 month-end report](../../docs/validation/e10-month-end-walkthrough.md)
for the synthetic setup, direct HTTP responses, persisted events/receipts,
projection and replay evidence, close watermarks, and cleanup. This is not a
test-proxy or browser/UI validation.
The [E16 report](../../docs/validation/e16-portal-statement.md) separately
records a real closed-period statement issuance and the known-ID read through
the auditor portal task; it does not change this walkthrough's E10 history.

The verified Aspire integration test
[`MonthEndCapitalizationTests`](../../tests/CoreBanking.Tests/MonthEndCapitalizationTests.cs)
exercises daily receipts for USD/CAD/EUR, the Development-only operations-
authorized explicit-date trigger, account capitalization, Finance receipts
sharing the date-derived period ID, replay idempotency, Finance close, fresh
trial-balance projection/watermarks, and per-currency balance. It also checks
empty-currency receipts for HarborCU. The related
[`FinancePeriodStatementTests`](../../tests/CoreBanking.Tests/FinancePeriodStatementTests.cs)
tests Finance's receipt and fresh-projection close gates.

The verified command was:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --filter 'FullyQualifiedName~MonthEndCapitalizationTests|FullyQualifiedName~FinancePeriodStatementTests'
```

Result: **3 passed, 0 failed, 0 skipped** in 31 seconds. This integration-test
evidence is separate from the direct runtime report. Neither evidence covers
CritterWatch navigation, browser authorization-code/PKCE login, in-flight
service-restart recovery, or raw Marten authorization-header inspection; those
remain explicit limits in the [implementation plan](../../docs/plans/05-core-banking-implementation-plan.md#e10-s2-deterministic-walkthrough-scripts).
