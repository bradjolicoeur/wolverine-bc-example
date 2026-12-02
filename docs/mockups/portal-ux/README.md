# Staff portal UX — round 2 clickable preview

Open **[index.html](index.html)** directly at `file://`. No build, server, CDN, network, credentials or backend. CSS, JavaScript and synthetic fixtures are inline. This is a **design proposal, not new production functionality**. Only this mockup and its documentation were changed; no `src/` or `tests/` edits.

## Decisions applied from Brad’s round-1 feedback

- Default journey: **Onboard → Open & fund → Post transactions → Run month-end → Review statement**. Nest Egg Savings is already published and selected; no Operations product-preparation prerequisite.
- Product preparation remains an optional Operations detour, showing draft → terms → publish.
- Keep role-handoff pauses **and** add Presenter overview with separate Teller, Operations and Auditor window links. Each real window means a separate role sign-in, not privilege switching. Separate browser profiles/containers are required to isolate cookies; ordinary tabs do not isolate authentication.
- Show a customer-friendly statement **and** a separate Finance journal-evidence toggle. Provide a seeded historical account and a journey-issued statement.
- Customer lookup includes synthetic document, locality and masked reference. Names, Checking/Savings type and short account references lead; identifiers stay in details/trace. Type and reference are **planned real metadata**, not inferred GUID suffixes.
- Initial funding allows **$0**, with **$500 suggested**. Funding is `openingAmount` on account opening, never an additional deposit.
- Party search, accounts-by-party, statement periods and all-status product reads are planned prerequisites, not fabricated existing endpoints. Architect’s concurrently authored [implementation specification 07](../../plans/07-portal-read-models-and-operations-spec.md) now proposes their contracts/authorization; none are implemented by this mockup.

## Click through the five-step journey

1. **Onboard / Teller:** Continue journey. Jane Doe and a DEMO- document are prefilled. Confirm synthetic-data requirements, review and submit. Fixture eligibility is checked; continue directly to opening.
2. **Open & fund / Teller:** Jane and published Nest Egg Savings carry forward. Search another customer or choose another published product; review $500 (or $0) and October 31 business date. Confirm, then see account reference and available balance. Review also has a known-rejection checkbox; uncheck to recover without creating duplicate accounts.
3. **Post transactions / Teller:** customer → account → deposit/withdrawal → amount, description and explicit business date → review → confirm. Post a $100 deposit, then a $75 withdrawal: $500 → $600 → $525. For insufficient funds, try a $900 withdrawal; the known **422** rejection leaves balance and activity unchanged. Edit to $75 and confirm. Success refreshes balance and transaction list, not just an accepted indicator. **Description is fixture-only: the current write contracts have no memo/description field.** Real support needs a contract/product decision, not an invented request field.
4. **Run month-end / Operations:** accept the explicit fixture-session handoff (or use Presenter overview). The opened account carries into the October close checklist. Each step has its own review/confirm, prerequisites, Running → Succeeded/Failed, and human-readable result:
   1. Run EOD; poll the returned job identity.
   2. Run final-day daily interest accrual.
   3. Capitalize month-end interest — **Development-only demo accelerator**.
   4. Close October 1–31 after receipt and Finance freshness/balance checks.
   5. Issue **one account statement**, not a tenant-wide bulk operation.
   Enable **Simulate one known period-close failure** before step 4. It fails on stale Finance projection, blocks issuance, and offers **Retry same fixture step**. Review/confirm again; the same logical period request is retained, no interest is applied twice. With the default $525 account the simplified selected-account fixture accrues/capitalizes $0.03; statement closes at $525.03. This is illustrative arithmetic, not the actual accrual engine.
5. **Review statement / Auditor:** accept the handoff; customer/account carry forward. Choose the newly issued October period and View statement. Toggle **Customer statement / Finance journal evidence**. Customer rows show opening deposit, deposit, withdrawal and capitalization. Paired GL evidence is separate; never sum both legs into a customer balance.

### Historical account and independent tasks

Search **Jamie Doe**, choose Nest Egg Savings **••4821**, select **September 2026**: seeded statement closes at **$1,025** ($1,000 + $50 − $25). It exists before the October workflow. Morgan/Alex demonstrate no accounts. An unmatched name demonstrates empty search; “No-issued-period fixture” demonstrates missing statements. No new account is given a statement until the checklist issues it.

Presenter overview’s links open independent fixture windows using `#role=...&page=...&bank=...`; these hashes are **not production authentication**. Windows start with their own fixtures; they do not sync Jane or her transactions. Use single-window handoffs for the continuous mockup story. Real shared tenant reads must supply cross-window continuity. Tenant picker changes isolated in-memory bank fixtures, **not a real claim/tenant change**. Reload clears that window; Reset clears the selected bank. Historical October writes are blocked after fixture period close; reset for a new scenario.

## Business-calendar honesty and real inputs

Evidence read: Finance `TriggerEndOfDayEndpoint.cs`, `GetEndOfDayRunEndpoint.cs`, `CloseAccountingPeriodEndpoint.cs`, `IssueStatementEndpoint.cs`, `AccountingPeriodCloseHandler.cs`, `StatementIssuance.cs`; Accruals `RunDailyAccrualEndpoint.cs`, `TriggerMonthEndCapitalizationEndpoint.cs`, `ScheduledBankDayHandler.cs`; Accounts deposit/withdrawal endpoints; Portal `PortalHttp.cs` allowlist and `Program.cs` role mappings.

| Step | Existing downstream input / actual behavior | UI implications |
|---|---|---|
| EOD | `POST /api/ops/eod` body `{tenantId}` → 202 `{jobId, tenantId, accepted}`; `GET /api/ops/eod/{jobId}` returns requested-at and service/initiator metadata, or 404. | **No business-date field, clock advance or completion status.** GET proves the recorded `EndOfDayRunStarted`, not completion of accrual/close. Lifecycle states in this mockup are explicitly simulated. 404 may be eventual visibility, not failure. Do not retry POST blindly: every call generates a new job ID. |
| Daily accrual | `POST /api/tenants/{tenantId}/accruals/daily`: `businessDate`, `timeZoneId: America/New_York`, `runKey: {tenant}:yyyy-MM-dd:Daily:calc-v1`, `calculationVersion: 1` → 202 queued. | Run key remains stable. Queued does not prove account count, amount or receipt completion; new evidence reads are needed. |
| Month-end capitalization | `POST /api/dev/tenants/{tenantId}/accruals/month-end`: `{businessDate}` → queued with **deterministic period ID and run key**. Development mapping only; date must be a completed calendar month-end, not after current New York business date. | October 31 is valid for this November 4, 2026 scenario. Label Development-only visibly. Preserve the returned period ID for close. This endpoint triggers work, not time travel. |
| Period close | `POST /api/finance/periods/close`: `tenantId`, `correlationId`, `periodId`, `periodStart`, `periodEnd`, `contractVersion: 1` → 202 queued. End date must be month’s final day. | Same period ID as capitalization. Handler requires **every date’s** applicable product/version/currency daily completion (or empty-batch USD/CAD/EUR receipts when no products), capitalization receipts for all expected currencies, fresh TrialBalanceReadModel and balanced Finance journals. |
| Statement issuance | `POST /api/finance/statements`: `tenantId`, `correlationId`, stable `statementId`, `accountId`, `productId`, `productVersion`, `periodStart`, `periodEnd`, `contractVersion: 1` → 202 queued. | One account at a time; values selected/generated, never typed GUIDs. Requires closed matching date range, fresh balanced Finance trial balance and a consistent-currency opening journal. Poll an actual artifact before showing ready. |

**The checklist is an instructional ordering, not an existing orchestration API.** EOD does not start the other steps. Capitalization does not automatically close the period. Issuance is separate. The mockup’s Running/Succeeded/Failed and totals must not be built by treating 202 as completion.

**Deliberately historical fixture:** September statement plus October 1–30 daily receipts/ledger readiness are seeded assumptions; October 31 runs in the UI. New opening and transaction dates are restricted to October for this prototype. The fixture is not a replay of every prior daily calculation, a real business-calendar mutation or a claim that backdating is unrestricted. A production-quality demo needs a deterministic historical seed/backfill, including all daily receipts and correct accrual totals; one final-day trigger alone cannot satisfy a real unprepared month close.

## API gaps and BFF allowlist work

All paths below are **downstream** `/api` routes. Real browser requests must use explicit `/bff` mappings with session-derived tenant, original payload validation, write protection and deliberate role enforcement; no generic proxy. Existing BFF roles described here are source-verified. Spec 07 proposes staff collection reads and FinanceRead = Operations OR Auditor for future statement/period/trial-balance reads; those expansions are not current behavior.

### Existing writes: what needs newly exposing?

| Existing write | Downstream role | BFF today / required change |
|---|---|---|
| `POST /api/accounts/{accountId}/deposits` | **Teller** (`teller`) | **Already allowlisted and mapped for Teller.** Reuse; no new downstream route needed. Input: `amount`, `currency`, `businessDate`; no description. Refresh existing balance/transactions reads. |
| `POST /api/accounts/{accountId}/withdrawals` | **Teller** | **NEW BFF allowlist + typed mapping**, same Teller restriction. Input matches deposit; insufficient funds returns 422. No description field. |
| `POST /api/ops/eod` | **Operations** (`ops`) | **NEW BFF allowlist + mapping**, Operations only. Also newly allowlist/map Operations `GET /api/ops/eod/{jobId}` for polling metadata, not inferred terminal status. |
| `POST /api/tenants/{tenantId}/accruals/daily` | **Operations** | **NEW BFF allowlist + mapping**, Operations only; tenant from authenticated session, stable run key and explicit date/timezone/version. |
| `POST /api/dev/tenants/{tenantId}/accruals/month-end` | **Operations**, Development only | **NEW Development-gated BFF allowlist + mapping**, Operations only. Must not leak a production route or silently bypass downstream environment gate. |
| `POST /api/finance/periods/close` | **Operations** | **NEW BFF allowlist + mapping**, Operations only; retain deterministic capitalization period identity. |
| `POST /api/finance/statements` | **Operations** | **NEW BFF allowlist + mapping**, Operations only. Auditor reads statements but **cannot issue** them. |
| Party registration, product draft/terms/publish, account opening | Existing respective Teller/Customer-service, Operations, Teller policies | Already mapped/allowlisted; no new write routes for the original journey. Optional product flow must retain Operations authorization. |

### Read capabilities and presentation

| Capability | Existing support | Needed for this design |
|---|---|---|
| Search customer by name, synthetic secondary details | Known-ID onboarding status only | **Planned** tenant-scoped party search; minimal synthetic document/locality/masked ref, eligible state, paging and role policy. |
| Published products by date | Existing allowlisted `GET /api/tenants/{tenant}/products?asOf=yyyy-MM-dd` and known-ID detail | Reuse. **Planned** Checking/Savings metadata; verify effective terms. |
| Draft/all-status products | Existing known-ID detail; published collection is insufficient | **Planned** all-status catalog for Operations, not an invented query parameter on the published list. |
| Accounts by party, friendly type/reference | Known account detail/balance/transactions already allowlisted for Teller, Customer-service, Operations and Auditor | **Planned** accounts-by-party, product/name joins and durable short-reference metadata. |
| Available statement periods | Known `GET /api/finance/accounts/{accountId}/statements/{statementId}` already allowlisted for **Auditor** | **Planned** account-to-statement index: ID, period, revision/freshness; no scanning or guessing IDs. |
| Customer statement vs Finance evidence | Artifact already filters deposit-liability lines and negates them into signed movements; it lacks an explicit opening-balance snapshot | **Approved direction; balance-snapshot design still needed.** Do not negate amounts again or reconstruct balances from current balance. Spec 07 uses source references and trial balance for Auditor evidence; raw diagnostics remain Development-only/Operations. Mockup paired GL rows and running/closing balances are explicitly illustrative, not promised existing Auditor reads. |
| Daily/capitalization/close/issuance progress and human totals | POSTs return queued; EOD GET has metadata only. Statement artifact read proves artifact existence; trial-balance read already Auditor-only in BFF. | **Implementation gap beyond the four planned collections:** spec 07 now proposes Finance period readiness, Accruals input-status, explicit FinanceRead expansion, and closed-period forwarding. Those are not implemented yet; terminal lifecycle/failure/totals semantics still need evidence. Do not invent lifecycle fields on EOD GET. |
| Transaction description | Existing deposit/withdrawal request lacks it | Decide extension vs UI-only/omission before real implementation. Mockup explicitly labels it not persisted. |

## Behind the scenes and write safety

Header disclosure shows illustrative commands, real contract shapes, IDs, event names, recurring `ScheduledBankDay` → `StartDailyAccrual` / `RunPeriodCapitalization`, RabbitMQ queues/exchanges and Finance artifacts. EOD `finance.eod`; daily/capitalization messages and `accounts.accruals`; accrual completion via `accruals.events` → `finance.accruals`; close `finance.period-close`; issuance `finance.statements`; Accounts transactions `accounts.events.v2 / account-transactions` → `finance.account-transactions`; Finance announcements `finance.events`. Manual triggers do not change the durable recurring schedule.

All responses, errors, timers, traces, journal labels, arithmetic and watermarks are fixture evidence only. A known insufficient-funds/validation rejection is distinct from an unknown timeout. On uncertain real writes, reconcile returned IDs/run keys, preserve exact payload and supported idempotency key, and do not assume every endpoint has generic idempotency. The failed/retried close fixture is a known no-close outcome; it does not demonstrate broker recovery or safely repeating a new EOD job.

## Browser verification and screenshots

Verified directly at `file://` in the integrated Chromium browser: all five journey steps, actual $0 opening and tenant isolation, keyboard-only onboarding advancement, opening rejection/recovery, deposit, insufficient funds with unchanged $600 balance, corrected withdrawal to $525, three initial month-end steps, failed close with issuance blocked, same-step retry, issuance, customer/Finance views at $525.03, seeded September statement, missing statement, empty customer search/accounts, optional publication, handoff cancellation, Presenter overview and all three role landing URLs, transaction re-entry without stale success, 390px mobile layout without page overflow, and trace Escape/focus return. No backend requests or production tests are claimed. Separate-window opening was additionally checked with explicit browser opens because the integrated host intercepts target-blank links rather than exposing Playwright popup events.

Screenshots are external session evidence, **not committed assets**:

`/Users/brad/.copilot/session-state/19e8e273-ae9a-413a-a32f-53b71d173615/files/portal-ux-mockup/round2/`

- `01-dashboard.png`, `02-opened-account.png`
- `03-insufficient-funds.png`, `04-transactions-posted.png`, `05-role-handoff.png`
- `06-eod-running.png`, `07-month-end-failed.png`, `08-month-end-complete.png`, `09-month-end-trace.png`
- `10-generated-customer-statement.png`, `11-generated-finance-evidence.png`, `12-seeded-historical-statement.png`
- `13-optional-product-detour.png`, `14-presenter-overview.png`
- `15-zero-funding.png`, `16-mobile-transactions.png`

Native labels, buttons/selects, search result buttons (Tab/Enter), visible focus, live announcements, reduced-motion spinner and native review/handoff dialogs are retained. The statement toggle is a labelled button group with pressed state, not an incomplete ARIA tab implementation. Narrow layouts stack controls and horizontally contain tables. Escape closes the trace or native dialog; closing returns focus.

## Remaining open questions for implementation

Brad’s seven round-1 choices are resolved; these are **new delivery details**, not reopened product decisions:

1. Implement Architect’s proposed Finance readiness / Accruals input-status reads. What terminal failure/count/amount evidence will drive the richer checklist lifecycle? EOD must remain “start recorded” in production until real completion semantics exist.
2. Should transaction descriptions become durable Accounts metadata (requiring API/event/read changes), or be omitted from the real form until supported?
3. Which deterministic historical seed/backfill and business-date policy should the live demo use? October needs every required day’s receipts, matched capitalization period IDs and ledger evidence; forcing a final-day job does not recreate a whole month.
4. The full customer opening/running/closing balance statement needs a separate Finance artifact/event design per spec 07; existing signed movements alone are insufficient. What balance-snapshot design is approved, and what isolated-browser-profile launch experience should the presenter use?
