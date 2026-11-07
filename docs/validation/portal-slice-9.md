# Portal slice 9 — independent acceptance record

**Validated:** 2026-11-06

**Scope:** spec 07 §§6–10, row 9; `docs/portal-usage.md`

**Runtime:** owned Development Aspire topology at `http://localhost:18088`; the
Portal and Aspire dashboard listeners were stopped after validation.

## Browser method and safety

Used local Playwright against the running Aspire services, with a new isolated
browser context for each bank/role check. No bank or role cookie was swapped in
an existing context. Sign-in went through the normal Demo Bank and Harbor
Credit Union links. Screenshots contain only synthetic demo data and no
password, cookie, bearer, CSRF, or session values.

The prepared history used the fresh, completed
`portal-history-v1` state at
`artifacts/portal-history-v1/483260182f294e99b41cf529f2edb6d5.json`. No October
daily, capitalization, close, or statement write was replayed against that
completed fixture. The single Demo Bank daily request below was intercepted
and aborted in the browser before reaching the BFF.

## Acceptance results

### Teller and product preparation

- **Demo Bank Teller:** searched the prepared customer by name, opened a new
  account with `$0.00`, then observed its balance separately. Posted a deposit
  and withdrawal through the Portal and observed each returned transaction ID
  in the Accounts transactions read. A withdrawal exceeding available funds
  returned the Accounts API's HTTP 422 rejection; no client-side balance check
  was treated as authoritative.
- **Harbor Credit Union Teller:** searched by name, selected the suggested
  `$500.00` opening, and observed the separate CAD balance read.
- **Unknown write outcome:** aborted a reviewed deposit before the BFF. The
  Portal kept the request unresolved, did not auto-replay, and offered only an
  explicit same-body/same-key replay. A forced browser-only `/bff/session`
  401 showed the sign-in page; the pending body/key remained unchanged and
  restored after normal sign-in without another POST.
- **Authorization:** Demo Teller navigation to Month-end showed the signed-role
  denial and issued zero BFF POSTs. Harbor login in a separate context cleared
  stale Demo selections; a Demo Party reference resolved as not found under
  Harbor rather than switching banks or exposing data.
- **Operations product preparation:** exercised draft → terms/version →
  publish → fresh catalog/effective-date reads through the UI. The returned
  product appeared as Published in the catalog and in the effective product
  results. The catalog also retained a separate unpublished draft; no IDs were
  typed into the form. The fresh catalog screenshots show the observed
  publication state.

### Operations, Finance, and statements

- EOD displayed and observed **“Start recorded”** only. It did not imply that
  a day or period completed.
- The Demo daily form emitted the canonical October request:
  `businessDate=2026-10-31`, `timeZoneId=America/New_York`,
  `runKey=demobank:2026-10-31:Daily:calc-v1`, `calculationVersion=1`. The
  browser route aborted it before BFF dispatch to avoid competing with the
  completed historical fixture.
- The fresh seed state records both accepted daily keys for that date:
  `demobank:2026-10-31:Daily:calc-v1` and
  `harborcu:2026-10-31:Daily:calc-v1`, each with `America/New_York` and
  calculation version 1.
- Harbor's newly opened account had no matching October opening/source-event
  evidence; the Operations flow blocked before dispatch rather than claiming
  acceptance.
- The fresh seed state is complete for both banks. A safe state-file check
  confirmed, without printing the IDs, that each capitalization response
  returned a period ID, the close body reused that exact ID, the closed-period
  observation was true, and the statement-artifact observation was true.
- Auditor views showed the historical October revision 1 in both currencies:
  opening `0.00`, closing `577.47` (USD for Demo Bank, CAD for Harbor Credit
  Union). Newly opened accounts had empty statement collections; they remained
  visibly distinct from the seeded October account. Auditor navigation to a
  Teller write task was denied and performed no write.
- The live seed contains only revision 1. Revision switching and legacy
  `null`-balance versus numeric-zero behavior are covered by client tests, not
  by a second live historical revision.

### Presenter, responsive layout, and read states

- Presenter displayed the actual signed `ops` identity, separate-profile
  instructions, and the warning not to share IDs, tokens, CSRF, cookies, or
  session data. The safe-handoff section contains instructions only; it does
  not pass identity or resource data.
- At a 390px mobile viewport, the Transactions page had no horizontal
  overflow (document and body widths both 390px). Keyboard tabbing reached the
  `Customer name` search input with `:focus-visible` and a visible focus
  outline; the searchbox had the accessible name “Customer name.”
- Delaying the real Party read exposed the loading message. A browser-only
  503 on an Accounts balance read displayed an unresolved/stale warning and
  “Not observed,” not a cached balance. The aborted-write flow displayed an
  error and unresolved outcome. New-account statement views showed an empty
  collection.

## Tests and builds

| Check | Result |
|---|---:|
| Client tests, final Architect revision (`npm test -- --reporter=dot`) | 34 passed, 0 failed |
| Client build, post-review (`npm run build`, includes `tsc --noEmit`) | passed |
| Portal tests, post-review (`dotnet test tests/CoreBanking.Portal.Tests --no-restore`) | 69 passed, 0 failed, 0 skipped |
| Direct process regression (`dotnet test tests/CoreBanking.Tests --no-restore --filter 'FullyQualifiedName~BffProcessSlice7Tests'`) | 1 passed |
| AppHost build (`dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --no-restore`) | passed |

The original live run had nine client tests. The post-review client suite adds
customer-service lookup/no-write coverage, delayed transaction observation and
resource-specific balance errors, plus successful and failed statement
list/artifact reconciliation cases. The direct process regression and AppHost
build above are results from the original live validation, not rerun here.

### Final independent replay revision (Architect)

The final automated run on 2026-11-06 passed all **34 actual App tests**, the
TypeScript/Vite production build, and the complete **69 Portal server tests**
(0 failed, 0 skipped). Existing NuGet NU1507 source-mapping warnings remain.
No live banking writes, shared-runtime lifecycle changes, or commits were made
for this revision; the original live results above are not a new walkthrough.

- Reproduces A `$25` accepted/observed followed by B `$50` losing its response,
  for the same account, another account, and another operation. Starting B
  removes A's reconciliation control. B's saved body/key remain protected,
  with editing disabled and no automatic POST; an explicit unchanged replay
  and exact B observation clear only B.
- Clearing is conditional on the captured request's operation, route, body,
  accepted ID, and original key. Opening/onboarding/product/daily/month-end
  acceptance callbacks also use their captured request, never a later shared
  pending value. EOD/close/issue read controls check saved request keys;
  statement reconciliation additionally checks its request account.
- Covers old EOD reads against different keys, IDs, routes, and operations;
  positive matching EOD reconciliation; a previous close against a newer
  close key; and matching/mismatched statement keys and account identities.
- Traced `AccountTransactionCommand.Execute` and `FailureResult`: the specific
  insufficient-funds 422 is returned before receipt insertion, event append,
  or message publication. A first-attempt withdrawal rejection permits
  correction/review. Unrecognized 422 and 409 remain protected. A prior unknown
  followed by this 422 stays protected, including after an accepted replay
  whose transaction read failed. Its accepted-ID reconciliation remains
  available and can clear only that captured request after observation.
- Session-expiry retention and cross-bank isolation/restoration are covered
  without exposing another bank's request or issuing an automatic replay.
  Earlier role, artifact-revision, and stale-message regressions still pass.

## Original live findings and limits

1. **Transaction observation had contradictory stale feedback.** The live
   transaction result and table showed the exact accepted transaction, while
   a page-level message still said “Transaction is not observed yet (1/6).”
   Evidence: `task-transaction-observed-teller-demobank.png`. The underlying
   transaction and exact-ID observation succeeded.
2. **Balance-read failure also marked the account list stale.** With only the
   balance GET forced to 503, the page correctly withheld the balance and
   showed an account-evidence warning, but also displayed “Account list is
   stale or unavailable” even though the account list had already loaded.
   Evidence: `task-stale-account-evidence-teller-harborcu.png`. This was
   misleading status copy, not a balance leak or write.
3. Session expiry was tested by forcing the session endpoint to return 401 in
   the browser; it was not an actual identity-provider token-expiration event.
   Product publication was confirmed by a fresh subsequent catalog/effective
   read; the captured screenshot is that read, not the transient post-publish
   confirmation banner.

The original live validation changed only the client tests and this document;
no production implementation was changed during that live run. The focused
post-review revision changes the client implementation and tests. It was
validated by the automated checks above; the live browser walkthrough was not
repeated. No commit was made. The owned AppHost shell and its associated Aspire
DCP processes were stopped; ports
18088 and 15888 no longer listened. The Docker CLI was unavailable, so no
Docker-level container inventory was possible.

## Focused post-review revision

- Customer-service users now have a **Customer/account lookup** home card and
  **Customer lookup** navigation item. The shared Party and Accounts-by-Party
  lookup is available read-only; account opening and Transactions remain
  Teller-only. Customer-service searches use the full directory rather than
  the eligible-only account-opening filter.
- Statement reconciliation records “observed” only after the current
  account-period list contains the exact requested statement/account, the
  artifact response returns that same identity and the list's exact revision,
  the revision is present in the artifact, and Finance reports the artifact
  fresh. List-only, failed, stale, wrong-ID, or wrong-revision outcomes remain
  unresolved and show that state explicitly.
- Transaction polling has its own pending message, which clears on exact-ID
  success without clearing unrelated state. Account-list, account-detail,
  transaction-list, and balance failures are kept separate; a balance 503
  leaves the already-loaded account list available and reports a balance-read
  error rather than an account-list failure.

## Sanitized screenshots

All files are under
`/Users/brad/.copilot/session-state/19e8e273-ae9a-413a-a32f-53b71d173615/files/portal-redesign-final/`.

- `dashboard-teller-demobank.png`
- `task-account-opened-teller-demobank.png`
- `task-account-opened-teller-harborcu.png`
- `task-zero-opening-teller-demobank.png`
- `task-suggested-opening-teller-harborcu.png`
- `task-deposit-review-teller-demobank.png`
- `task-deposit-observed-teller-demobank.png`
- `task-transaction-observed-teller-demobank.png` — contradictory stale poll feedback
- `task-withdrawal-observed-teller-demobank.png`
- `task-pending-write-teller-demobank.png`
- `task-expired-session-teller-demobank.png`
- `task-unauthorized-ops-teller-demobank.png`
- `task-bank-clearing-teller-harborcu.png`
- `task-product-catalog-ops-demobank.png`
- `task-product-published-ops-harborcu.png`
- `task-eod-recorded-ops-demobank.png`
- `task-operations-prerequisite-blocked-ops-harborcu.png`
- `task-finance-evidence-auditor-demobank.png`
- `task-historical-statement-auditor-demobank.png`
- `task-historical-statement-auditor-harborcu.png`
- `task-new-account-no-statement-auditor-demobank.png`
- `task-new-account-no-statement-auditor-harborcu.png`
- `task-presenter-overview-ops-demobank.png`
- `task-mobile-transactions-teller-harborcu.png`
- `task-loading-search-teller-harborcu.png`
- `task-stale-account-evidence-teller-harborcu.png`

## User-authorized additional race revision — Tester, 2026-11-07

Brad explicitly authorized this additional cycle after the three-cycle
escalation, selecting Tester to revise App. Designer, Backend, Platform and
Architect remain locked out of App revision. This section reports Tester's
implementation and execution evidence, **not independent review approval**.

### Pending identities and operation ownership

- Async acceptance and error transitions now compare the captured operation,
  path, serialized body and original key before replacing pending state.
  Acceptance/outcome flags may transition within that identity; the transition
  API cannot change identity fields. A missing or replaced request is not
  resurrected. Error transitions merge into the current matching request,
  preserving an accepted ID obtained before a nested read failure.
- Initial writes and explicit replays share a synchronous in-flight write
  guard. Each busy operation owns a separate release token. Read completion
  cannot release a write/replay's token; nested reads, bounded-poll waits,
  errors and duplicate release paths preserve the remaining owners.
- Unmounted instances cannot replace/clear storage, save operations state or
  expire a later mounted session. The pending identity remains bank-scoped
  across session expiry. No automatic monetary/process POST retry was added.

### Final automated results

| Command | Result |
|---|---:|
| `cd src/CoreBanking.Portal/ClientApp && npm test -- --reporter=dot` | **42 passed**, 0 failed |
| `cd src/CoreBanking.Portal/ClientApp && npm run build` | TypeScript and Vite passed |
| `dotnet test tests/CoreBanking.Portal.Tests/CoreBanking.Portal.Tests.csproj --no-restore -v quiet` | **69 passed**, 0 failed, 0 skipped |
| `git diff --check` | passed |

The eight new deterministic actual-App cases cover the exact original
list → replay → artifact → draft ordering (now blocked while the list is held),
late old replay success/failure/401 after a newer mounted B is saved, late old
initial-write success/failure after B, and unrelated read success/failure while
a replay and nested transaction read are outstanding. The latter also checks
accepted-ID preservation and the prior-unknown insufficient-funds 422 rule.
Existing first-attempt 422 correction, same/different-account/request guards,
customer-service permissions and statement identity/revision/freshness tests
remain passing.

### New actual browser validation

Started an owned, fresh Development Aspire topology with the **unchanged**
`--PortalHistory:Enabled=true` preparation runner after confirming the fixed
service listeners and Podman container inventory were empty. The runner's
state file for this topology is
`artifacts/portal-history-v1/a1b37db3c99548e898cc3e511d550bb0.json`.
No backend, realm, seed implementation or configuration was changed.

Used ten isolated Chromium contexts: Teller, Customer-service, Auditor and
Operations for each bank, plus a separate Teller replay-ownership context for
each bank. Both **Demo Bank/USD** and **Harbor Credit Union/CAD** passed:

- Real Accounts 422 for an excessive withdrawal leaves **Edit** enabled and
  no unresolved pending request. Corrected 5-unit withdrawals and offsetting
  5-unit deposits return transaction IDs that are subsequently observed, with
  no contradictory pending-poll message.
- A browser-only balance GET 503 reports a balance-read problem without
  marking the already-loaded account directory stale.
- Customer-service home/navigation exposes customer/account lookup, queries
  the full directory and reads Accounts-by-Party. Transactions is denied.
  Customer-service and Auditor checks each perform zero BFF POSTs.
- Auditor reads the actual October list and exact fresh revision artifact.
  Teller-only navigation is denied. Operations Presenter shows its actual
  signed role rather than a switched identity.
- Holding the real Finance statement-list GET keeps replay and product draft
  creation disabled. Releasing it and observing the exact fresh artifact clears
  A. A subsequent browser-aborted draft B preserves its unresolved body/key.
  No historical statement issue/replay POST reaches the BFF.
- A browser-held replay POST stays busy after an unrelated real effective
  Products GET completes. Its nested transaction GET also stays busy; a
  browser-only nested 503 releases the remaining busy owner while retaining
  the accepted ID, original body/key and unresolved outcome. These replay
  POSTs are intercepted before reaching the BFF.

All real banking activity was confined to the owned disposable topology.
Credentials remained in browser automation memory; cookies/tokens were not
exported. Hidden CSRF values were never read into diagnostics. Initial
automation retries corrected selector visibility/accessibility assumptions,
not production defects; unsuccessful scratch screenshots were removed.

### New screenshot evidence

All **24 final screenshots** and the sanitized `results.json` /
`busy-results.json` are under:

`/Users/brad/src/wolverine-bc-example/artifacts/tester-pending-race-20261107/`

For **each** `demobank` and `harborcu`, the final screenshot suffixes are:

- `insufficient-funds-editable.png`
- `withdrawal-observed.png`
- `deposit-observed.png`
- `balance-error-separated.png`
- `customer-service-read-only.png`
- `auditor-fresh-statement.png`
- `deferred-list-replay-blocked.png`
- `deferred-list-draft-blocked.png`
- `draft-B-retained.png`
- `presenter-signed-ops.png`
- `held-replay-read-cannot-unlock.png`
- `nested-read-failure-owner-released.png`

The validation-owned AppHost was gracefully stopped after browser evidence
capture. No commit was made; other agents' existing worktree/Squad changes were
preserved. This revision is ready for the coordinator's independent review.
