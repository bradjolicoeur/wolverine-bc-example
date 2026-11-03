# Core Banking Demo Portal — UI Specification

**Status:** Proposal for review; not implemented. The frontend stack, browser
authentication client, hosting and the scope gates below require approval
before implementation. This specification consumes the existing context HTTP
APIs; it does not authorize new business routes or changes to domain behavior.

## Purpose and boundaries

Give a presenter a single, role-aware local portal for demonstrating the
synthetic bank workflows already implemented across Party, Products, Accounts,
Accruals and Finance. Make tenant isolation, authorization, asynchronous
messages, projection freshness, idempotency and the distinction between an
accepted command and a completed workflow visible rather than hiding them.

This remains a **synthetic teaching example**, not a bank, accounting product,
KYC/AML implementation, payment rail, regulatory control or production-ready
customer portal. Use only fixture identities, synthetic names/documents and
invented amounts. Never collect actual customer data or bank credentials.

### Hard architecture boundaries

- The five context APIs remain the business interfaces. The portal must call
  their existing HTTP endpoints and display their returned contracts. No
  database access, shared persistence, copied domain rules, invented backend
  statuses, synthetic completion claims or cross-context transactions.
- The portal may sequence independent API calls for a guided demo, but must
  explain each context's ownership and asynchronous boundary. It cannot imply
  one atomic workflow across services.
- Server authorization and canonical tenant resolution remain authoritative.
  Hiding or disabling a UI control is convenience only, not a security check.
- Do not add operations dependent on licensed CritterWatch actions. Link to its
  existing console as a separate read-only diagnostic surface; do not claim an
  unverified pre-filtered/deep link.

## Recommended implementation shape (proposal)

**Recommend:** a small .NET 10 ASP.NET Core portal/BFF, composed as a new
Aspire project, serving a Vite-built React/TypeScript UI from the same origin.
Keep the BFF deliberately thin: handle browser sign-in/session and forward
allowlisted requests to the existing five context HTTP APIs. Do not put banking
rules, data stores, scheduled jobs or elevated service identities in the BFF.

This fits the .NET/Aspire host and existing Keycloak setup while keeping
bearer tokens out of browser storage and avoiding browser-to-service CORS
configuration. Use an OIDC authorization-code flow with S256 PKCE, a
server-side protected session, an `HttpOnly`, `Secure`, appropriately
`SameSite` cookie, CSRF defenses for writes, and allowlisted BFF forwarding.
Forward the **validated signed-in user's access token** to the target context
API; never substitute a client-credentials/service token, elevate roles,
rewrite tenant identity or log tokens. Protect session/token material and
configure redacted request logging.

There are two distinct existing public clients. `core-banking-api` is used for
the local password-grant/CLI request demos; it is **not** the browser-login
helper's client. The existing helper
(`src/CoreBanking.AppHost/scripts/browser-login.py`) uses the separate public
`core-banking-browser` client with authorization code + S256 PKCE and callback
`http://localhost:18084/callback`. That callback is reserved by the helper. It
only validates the token against Accounts `/ping`, saves no token, and does not
provide a portal session or UI. Neither client is a portal client, and the
current setup has no portal/BFF callback or browser-to-context CORS contract.
Do not silently repurpose either client/callback or add client credentials to
frontend assets. Before implementation, agree the portal's OIDC client and
flow, exact local callback/logout URLs, issuer allowlist and any secret delivery
through Aspire parameters/user-secrets; do not assume or introduce a
client-credentials flow for a human portal. Choose a new local portal port that
does not collide with existing services. No API CORS change should be needed
if browser traffic is same-origin to the BFF.

**Alternative:** a browser-only SPA using a new public Keycloak client and
authorization code + PKCE, with access tokens in memory and direct calls to the
five services. This avoids a BFF but exposes tokens to browser JavaScript and
requires explicit per-service CORS, refresh/expiry and cross-origin policy
decisions. Do not use localStorage for tokens. Select this only if the team
prefers that trade-off.

## User identity and task-first navigation

Show the two configured demo banks (`demobank` / Demo Bank and `harborcu` /
Harbor Credit Union) as **sign-in issuer choices**, not as an authorization
claim or a trusted tenant selector. The validated issuer and its canonical
`tenant_id` determine the bank. Display the resolved bank and role from the
validated session; do not let a path, query parameter, form field or header
change the user's bank. A bank mismatch or unknown issuer must fail closed.

| Bank role | Tasks/actions the API permits (portal gating is only a convenience) |
|---|---|
| `customer` | Review own Party profile and read own accounts only. No onboarding, account opening, product management or Finance operations. Account APIs deliberately return 404 for another party's account. |
| `teller` | Onboard synthetic Parties, read onboarding status, open accounts, and service same-bank accounts including deposits, withdrawals, holds and lifecycle changes. |
| `customer-service` | Onboard/update synthetic Party profiles and read onboarding status; same-bank account reads only. Cannot open or service accounts. |
| `ops` | Prepare/manage Products, trigger daily Accruals and Finance EOD/period/statement operations; read EOD jobs and Development-only journal diagnostics. Can read same-bank accounts. |
| `auditor` | Review same-bank accounts and Party status/profile, trial balance, closed periods and statements. No write controls. |

The home screen is a **task launcher**, not a row of context-owned CRUD tabs.
Show task cards only when at least one API action in that task is permitted by
the signed-in role; label blocked cross-role steps with the required role
instead of offering an unauthorized action. A task card describes a business
goal, its prerequisites, the next permitted action and the result the APIs can
actually confirm. Where a workflow crosses roles, provide a handoff containing
only safe synthetic resource IDs and the next-step instructions; each person
signs in with their own bank identity. Never switch roles, impersonate another
user, or imply one person can complete steps their token cannot authorize.

Initial task cards:

| User goal | Permitted action / role | Prerequisites and observable outcome |
|---|---|---|
| **Onboard a synthetic customer** | Register profile and read onboarding state — teller or customer-service | Synthetic name/document; keep returned Party ID and onboarding case ID. Status API exposes its own state/reason and projection position; allow for initial 404/Pending. |
| **Prepare a deposit product** | Draft, define effective terms and publish — ops | Explicit effective date and valid terms. Keep returned product ID/version; use the published catalog for the chosen business date to confirm availability. |
| **Open and fund an account** | Open, read and post opening or later deposit — teller | Handoff from Party onboarding and ops product setup: eligible Party ID, published product ID/version, explicit bank business date, currency. Keep the created account ID and use a stable key per idempotent write. Balance/transaction projections may lag. |
| **Manage funds and holds** | Deposit, withdraw, place/release a hold — teller | Existing account ID, matching currency, positive two-decimal amount, explicit business date and a stable key for each supported write; read account projections for the resulting transaction. |
| **Change account status** | Freeze/unfreeze, mark dormant/reactivate or close — teller | Existing account ID, allowed current lifecycle state, reason code and business date; close also requires zero balance and no active holds. The API response and subsequent account read are evidence; no UI-only transition. |
| **Run daily accrual** | Queue explicit-date run — ops | Configured bank, date, timezone and exact stable run key. The 202 response confirms queued work only; no public batch-status/read endpoint exists. |
| **Complete month-end close** | Request Development-only month-end capitalization and Finance close — ops | Completed month-end date; close also requires daily/capitalization receipts and a fresh balanced trial balance. These cross-service receipt checks have no general public read endpoint, so do not mark prerequisites satisfied from client-side assumptions. Keep this task follow-up/manual until its completion evidence can be safely established; accepted requests and a closed-period read remain distinct. |
| **Review statements** | Read trial balance, closed periods and statements — auditor; issue/reissue remains ops-only | Use an existing period/statement ID. Read-only review shows the Finance API's projection freshness and immutable statement revision; no list/search route is currently available. |
| **Investigate a failure or delayed operation** | Read EOD audit job or Development-only journal diagnostic — ops; read trial balance/statement evidence — auditor | Start with an ID returned from the operation or supplied by the presenter. Existing reads show only the evidence they expose; they are not a general failed-message or workflow-status API. A missing resource or queued state is not a fabricated failure diagnosis. |

Keep the global shell small: **Tasks** (role-filtered task cards), **My recent
items** (only IDs/outcomes observed in the current browser session; not a new
backend history), sign-in/session controls, and a contextual **Behind the
scenes** disclosure on a task step. That disclosure may identify the owning
context, API route, known event/message path, and API-returned projection
watermarks or status. Do not make context names the primary navigation, or
invent workflow-status APIs, correlation IDs, telemetry, progress, or deep
links. The existing API route/role mapping later in this specification is an
integration appendix, not a navigation model.

There is no current account-list/search API and no Party collection/search
route in the reviewed HTTP surface. A task must begin from the creation
response or an existing synthetic resource ID supplied by the presenter; do
not make up list/search behavior or scan IDs. A separate account search, party
directory or customer self-service expansion is a future API/design decision.

## Demonstration journeys

### MVP: Role-separated task handoff from Party to Finance evidence

Run the business goals as separate role-authenticated tasks, with explicit
handoffs:

1. **Teller/customer-service — Onboard a synthetic customer.** Register a
   `SYNTHETIC ...` Party with a `DEMO-...` document and preserve the returned
   Party/case IDs in the current session. Read the actual onboarding endpoint;
   distinguish a temporary 404/Pending projection from a final API state.
2. **Ops — Prepare a deposit product.** Create the synthetic product, define
   and publish an effective-dated version, then confirm it through the catalog
   for an explicit business date. Hand off product ID/version and terms, not an
   ops credential.
3. **Teller — Open and fund an account.** Continue only with an eligible Party
   and published Product. Submit one stable idempotency key and explicit
   business date; preserve the returned account ID. Read balance/transactions,
   post a distinct teller deposit when intended, and show projection freshness
   as returned by Accounts.
4. **Teller — Manage funds/holds or change account status.** From the known
   account ID, use the relevant task action, explicit date, reason/currency
   fields and stable key. The API validates available funds and allowed
   lifecycle transitions.
5. **Ops — Run daily accrual or request Finance EOD.** Treat these as separate
   operations. The EOD job records acceptance/provenance; the Accruals 202
   response means queued only. Neither implies the other completed.
6. **Auditor — Review Finance.** Read the trial balance and compare its
   `projectionPosition` with `projectionTargetPosition`; call it current only
   when the Finance response says so. Read statements/closed periods by known
   IDs. Do not infer completion from an ops screen or CritterWatch status.

No single identity is expected or allowed to perform this entire journey.
Each handoff uses returned IDs, stable request keys where the API defines them,
and a new sign-in as the next authorized bank role. The portal may preserve
non-secret IDs in its current session for resumption, but that is navigation
state—not persisted workflow state or a server-side saga.

### Follow-up journey: month-end and statements

Only expose month-end capitalization when the Development-only route is
available. Use the existing explicit business-date flow and preserve its stable
run key. Show Finance period close as queued until a closed-period read proves
completion; require displayed receipt/projection prerequisites and a current,
balanced trial balance before offering the close action. Statements are
immutable revisions; reissue requires a reason and must not overwrite the old
revision. This is a follow-up until end-to-end gates and the exact supported
date range are verified in the portal's runtime environment.

## Appendix A — HTTP integration reference

The route templates and input/output shapes below are from the current context
HTTP surface. Keep URLs, request DTO fields, methods and statuses aligned with
the source; no new API is implied. Context base URLs are configured through
Aspire service discovery/configuration, not hard-coded into browser code.

| Context / action | Existing HTTP contract | Role / request and response behavior |
|---|---|---|
| Party registration | `POST /api/tenants/{tenantId}/parties` | `teller` or `customer-service`. `RegisterPartyRequest`: `syntheticName`, `syntheticDocument`, optional `partyId` and optional `profile`. Requires synthetic-only name/document rules. **201** returns `partyId` and `onboardingCaseId`; duplicate Party or same idempotency key with changed body is **409**; invalid synthetic/profile/key input is **400**. Optional `Idempotency-Key` replays the original response only for the same body. |
| Party onboarding status | `GET /api/tenants/{tenantId}/parties/{partyId}/onboarding` | `teller`, `customer-service`, `auditor`. **200** includes API `state`, optional `reasonCode`, `lastUpdatedVersion` and `lastUpdatedPosition`; **404** can occur before its async projection appears. Do not replace these with local invented state. |
| Party profile | `GET /api/tenants/{tenantId}/parties/{partyId}/profile`; `PUT` on the same path | GET: teller, customer-service, auditor, or the customer whose `party_id` owns the Party. PUT: teller/customer-service. GET returns masked synthetic tax IDs. PUT accepts `{ "profile": ... }`, validates the full profile and returns the saved profile; missing Party is **404**, invalid profile **400**. |
| Party synthetic screening | `POST /api/tenants/{tenantId}/parties/{partyId}/kyc` | Teller/customer-service. Registration already queues its synthetic screening; this endpoint is only for the explicit existing-party operation. **202** means requested, **404** means no Party. Do not present it as a third-party KYC check. |
| Product catalog | `GET /api/tenants/{tenantId}/products?asOf=yyyy-MM-dd`; `GET /api/tenants/{tenantId}/products/{productId}` | Ops/teller/customer-service/auditor. List requires explicit bank business date and returns latest published effective version per product; missing/invalid `asOf` is **400**. Product detail is context-owned. |
| Product management | `POST /api/tenants/{tenantId}/products`; `POST /api/tenants/{tenantId}/products/{productId}/versions`; `POST /api/tenants/{tenantId}/products/{productId}/versions/{productVersion}/publish`; `POST /api/tenants/{tenantId}/products/{productId}/retire` | Ops only. Draft uses `{name}` and returns **201**; optional stable idempotency key replays the draft. Terms use `ProductTerms`: `effectiveFrom`, `currency` (`USD`/`CAD`/`EUR`), `annualInterestRate`, `feeRules[]`, `dayCountConvention` (`Actual365`/`Actual360`) and `roundingPolicy` (`ToEven`/`AwayFromZero`); invalid terms are **400**, duplicate effective date is **409**. Publish is repeatable/idempotent. Retirement is terminal; catalog visibility is projection/event driven. |
| Account opening | `POST /api/accounts` | Teller only; tenant comes from validated bank identity (there is also a named-tenant opening route, `POST /api/tenants/{tenantId}/accounts`). The source request DTO is `OpenAccountRequest(decimal OpeningAmount = 0, string Currency = "USD", string? PartyId = null, Guid? ProductId = null, int? ProductVersion = null, DateOnly? AsOf = null)`. JSON fields use `openingAmount`, `currency`, `partyId`, `productId`, optional `productVersion`, and required explicit `asOf` business date; validation requires the Party ID, Product ID and date (the version remains optional). Example: `{"openingAmount":125.50,"currency":"USD","partyId":"<eligible synthetic party GUID>","productId":"<published product GUID>","productVersion":1,"asOf":"2026-10-20"}`. **201** returns `{id}` and `Location`; invalid values or Party/Product facts not yet available are **400**; same key/different request is **409**. A same-key/same-request retry returns the original account. |
| Account read / balance / transactions | `GET /api/accounts/{id}`; `GET /api/accounts/{accountId}/balance`; `GET /api/accounts/{accountId}/transactions` | Customer (own account), teller, customer-service, ops, auditor. Responses include account or projection fields; balance/transactions expose stream/projection positions. **404** means absent or customer ownership denied. Balance `?asOfTimestamp=<ISO-8601 with UTC offset>` is **recorded-time replay**, not business-date replay. |
| Account servicing | `POST /api/accounts/{accountId}/deposits`, `/withdrawals`, `/holds`, `/holds/{holdId}/release`, `/freeze`, `/unfreeze`, `/dormancy`, `/reactivate`, `/close` | Teller only. Deposit/withdrawal body: `amount`, `currency`, `businessDate`; place hold: `holdId`, `amount`, `currency`, `businessDate`; release: `currency`, `businessDate`; lifecycle: `reasonCode`, `businessDate`. These routes use their existing operation-specific DTOs and require `Idempotency-Key`. Amounts are positive, at most two decimal places, currency must match the account; balance/hold/lifecycle guards are server-owned. Deposit success is **200** with `transactionId`; read projections may lag. |
| Accruals daily / month-end run | `POST /api/tenants/{tenantId}/accruals/daily`; Development-only `POST /api/dev/tenants/{tenantId}/accruals/month-end` | Ops only; route tenant must match the validated identity. The daily `RunDailyAccrualRequest` fields are `businessDate`, `timeZoneId`, `runKey`, and `calculationVersion` (C# default `1`, and the handler requires exactly `1`). Send the explicit JSON body `{"businessDate":"2026-10-30","timeZoneId":"America/New_York","runKey":"<tenantId>:2026-10-30:Daily:calc-v1","calculationVersion":1}`; replace only the tenant/date consistently in route, body and key. Month-end request is `{"businessDate":"YYYY-MM-DD"}` for a completed calendar month-end, with stable run identity generated by the service; the Development-only route returns **202** `{periodId,runKey,businessDate,status:"queued"}`. Daily **202** `{runKey,status:"queued"}` is also enqueue acknowledgement only. There is no public batch/receipt-status GET. |
| Finance EOD | `POST /api/ops/eod`; `GET /api/ops/eod/{jobId}` | Ops only and request `tenantId` must match the authenticated bank. POST returns **202** with a generated `jobId`; this route has no stable idempotency contract, so never resubmit to poll. GET returns the accepted audit record (**404** until visible or if absent/other tenant). It does not prove a close or trigger Accruals. |
| Finance journals / trial balance | Development-only `GET /diagnostics/tenants/{tenantId}/journals/{id}`; `GET /api/finance/trial-balance` | Journal diagnostics: ops only, **404** until the source fact is consumed. Trial balance: auditor only; response includes `isCurrent`, `projectionPosition`, `projectionTargetPosition`, `eventStorePosition`, lines and progress timestamps. Compare projection position to the journal target, not the total event-store position. |
| Finance close / statements | `POST /api/finance/periods/close`; `GET /api/finance/periods/{periodId}`; `POST /api/finance/statements`; `POST /api/finance/statements/reissue`; `GET /api/finance/accounts/{accountId}/statements/{statementId}` | Ops queues close/issue/reissue; auditor reads closed periods and statements. Close body: `tenantId`, `correlationId`, `periodId`, `periodStart`, `periodEnd`; issue body: `tenantId`, `correlationId`, `statementId`, `accountId`, `productId`, `productVersion`, `periodStart`, `periodEnd`; reissue body: `tenantId`, `correlationId`, `statementId`, bounded `reason`. The current contract defaults `contractVersion` to 1. Close requires a month-end end date. POST **202** is `queued`/`reissue-queued`, not completion. Read a period/statement to verify the result; a not-yet-completed or absent record can be **404**. Statements are captured immutable revisions. |

Every context resolves the canonical bank from a validated configured issuer;
route tenant values are checked against it. Authentication failures are **401**;
wrong role, unknown bank or explicit cross-bank route are **403**. Preserve
context status codes and `application/problem+json`/error bodies when present.
Do not treat every **404** as eventual consistency: account ownership is
intentionally hidden behind 404, and resource absence is also 404. Explain
known retryable projection windows next to the relevant action.

## Interaction, freshness and error behavior

- **Writes:** one deliberate submit, pending/disabled button while request is
  active, confirmation of action and bank/date/amount, and visible response ID.
  Never blindly auto-retry a POST or resend on polling. Reuse an identical
  payload and exact stable key only where the API contract documents
  idempotency. An uncertain network outcome is displayed as *outcome unknown*,
  not *failed*; allow reconciliation by the returned resource ID where one is
  known. EOD lacks an idempotency/list-recovery surface, so an ambiguous EOD
  timeout needs operator reconciliation, not another POST.
- **Queued work:** preserve HTTP `202` as Accepted/Queued. Show separate
  workflow stages only when supported by a real read endpoint or documented
  API evidence. No status endpoint means state “completion not observable in
  this UI,” not a made-up progress bar or green check.
- **Task progress:** organize the screen around the user's business goal and
  show only the next actionable step, prerequisites, and evidence returned by
  real API calls. Distinguish a step not started, request in flight, accepted,
  observed by a read endpoint, and outcome unknown as **client interaction
  states**, not server workflow statuses. Never infer that a prior context's
  action completed from a later context's queued response. Keep an authorized
  role handoff explicit; starting a new session as another role does not
  promote or impersonate the current user.
- **Behind the scenes:** make context ownership, API route and known message
  flow a secondary, expandable explanation for the current task step. Show
  correlation IDs, traces or event details only if an existing response
  actually provides them and they are safe to display. Use only returned
  projection positions/timestamps for freshness; do not generate fake
  telemetry to fill gaps.
- **Projection polling:** first read immediately, then bounded refresh with
  backoff and an explicit manual refresh affordance; at most 10 reads or 60
  seconds per gate, whichever comes first, matching existing demo practice.
  Stop on unexpected `400/401/403/409`, 5xx or exhausted budget. Surface the
  returned positions/timestamps and leave a stale indicator visible.
- **Errors:** `401` → sign in again; `403` → explain role/bank access denied
  without suggesting a tenant override; `400` → show field-level validation
  safely; `404` → distinguish resource not found from documented projection
  delay or customer ownership ambiguity; `409` → preserve the original input
  and explain the key/body conflict. For network loss/timeouts, retain
  non-secret form data and explain whether retry with the same stable key is
  safe for that exact endpoint.
- **Money and time:** use decimal string/number formatting without binary-float
  rounding; show account currency and reject unsupported client-side precision
  as a convenience while relying on API validation. Label `businessDate` as a
  bank-calendar date, display timezone on accrual operations, and label
  `asOfTimestamp` as recorded event time (instant with UTC offset). Never
  relabel recorded timestamp, occurrence time or business date as one another.
- **CritterWatch:** link to `http://localhost:18083` in a new tab with clear
  “separate monitoring console” wording. Do not synthesize deep links or claim
  licensed actions work unless separately verified.

## Non-goals and explicit API/product gaps

- No customer/product/account list/search, no directory browsing and no account
  recovery lookup are invented. The current surface has no account collection
  or general Party list/search endpoint.
- No daily Accruals batch-status/read endpoint; no public receipt endpoint;
  no unified end-of-day orchestration; no Finance EOD list/idempotency/recovery
  lookup when a newly generated job ID was lost. Keep those limitations visible.
- No bank provisioning, real KYC, actual payments, currency conversion,
  reconciliation, statements-as-of query, posting correction workflow, manual
  event editing or database-backed UI shortcuts.
- No CritterWatch replay/discard, restart, repair or other operator action
  dependencies. No claim that monitoring health and business projection
  correctness are interchangeable.
- No cross-bank admin role and no UI-only authorization.

## Known issue kept outside this UI scope

The fresh-clone E12 report records a Finance dead-letter
`RejectedBankTenantException` and a CritterWatch Finance/demobank Event Store
view with idle projections/high-water mark `1`, while the Finance trial-balance
API reported `isCurrent=true` at position `1`. The CritterWatch projection
display mapping remains unresolved in that report. This discrepancy is pending
separate diagnosis; it is not evidence that the portal should hide Finance,
assume CritterWatch is authoritative, or gate its display on an all-green
monitor. The portal should display the Finance API's own freshness response
and link to monitoring with the discrepancy clearly treated as an independent
diagnostic.

## Incremental task-delivery plan and exit gates

1. **Approve task scope and product/auth decisions.** Confirm the initial
   business goals and cross-role handoffs, BFF/SPA choice, new Keycloak client
   and redirect/logout contract, portal port and local-only deployment. No
   implementation starts before this gate.
2. **Host, identity and task launcher.** Add only the approved Aspire portal
   resource, same-origin session flow, allowlisted token-forwarding foundation
   and accessible role-aware task cards. Exit when both bank issuers can sign
   in, role-specific cards match the API permissions, sign-out/expiry works,
   API `401/403` remain intact, and no token appears in browser storage, logs
   or assets.
3. **Onboard a synthetic customer / prepare a product.** Deliver these as
   separate tasks for teller/customer-service and ops respectively, with safe
   ID handoff and a new authorized session between roles. Exit with two-bank
   role/error coverage, actual onboarding/catalog evidence, visible projection
   freshness where returned, and safe same-key replay.
4. **Open and fund / manage funds / change account status.** Build guided
   teller tasks from existing account APIs, preserving returned IDs and
   per-operation idempotency keys. Exit with ownership/tenant tests, exact
   decimal/date behavior and no false completion when projections lag.
5. **Run daily accrual / month-end / review statements / investigate.** Add
   ops and auditor task cards only for their permitted actions and actual
   reads. Keep month-end follow-up/manual until prerequisites unavailable in
   the public API can be demonstrated without assumptions. Exit with `202`
   explicitly distinct from completion and only API-backed Finance freshness,
   period and statement evidence.
6. **Demo hardening.** Run the role-separated tasks against a disposable Aspire
   stack, test handoff/resumption, add accessible loading/stale/queued/unknown
   states, keyboard and responsive checks, sanitize screenshots, and document
   reset/replay limitations. Do not use the unsettled CritterWatch discrepancy
   as a business-correctness assertion.

No estimates are assigned; order reflects API/auth dependencies, not a schedule.

## Acceptance criteria and validation strategy

- Every primary card starts with a user goal (onboard, open/fund, service or
  change account status, run accrual/close, review or investigate), not a
  context name or generic CRUD action. The card identifies the permitted role,
  prerequisites, next API action and evidence that can actually confirm it.
- A presenter can sign in as approved local roles in each bank and see the
  validated bank/role. Wrong-bank, wrong-role, anonymous and expired-session
  cases produce the existing `401/403` behavior without cross-tenant data.
  Cross-role tasks require a new authorized session; the portal never elevates
  privileges or implies the complete journey is a single-user workflow.
- Tasks use only mapped APIs and visibly distinguish a request in flight,
  accepted/queued, observed by an actual read, and unknown outcome as UI
  interaction states—not invented backend statuses. All eventual-consistency
  waiting is bounded; no unbounded polling or repeat write occurs.
- A user can resume a task in the current session from API-returned resource
  IDs and reuse a documented stable key only with the identical request.
  There is no implied server-side task history, workflow status endpoint or
  cross-context transaction.
- Duplicate/replayed writes use the exact same request and key when supported;
  changed-body key conflicts remain visible. A timed-out non-idempotent request
  is never silently repeated.
- Behind-the-scenes details are secondary and tied to the selected task step.
  Context ownership, API routes and known message paths are factual; correlation,
  tracing and workflow progress are shown only when actual API/approved runtime
  evidence supplies them.
- Customer account/profile access is limited to the validated `party_id`;
  staff role controls match the existing API policy matrix. UI gating tests are
  not substitutes for API authorization tests.
- No API token, client secret, password, authorization code, connection string
  or synthetic document value appears in built frontend assets, URLs, logs,
  browser persistent storage, traces, or saved screenshots.
- Forms, loading/stale/queued/error states and bank/date labels are keyboard
  accessible, screen-reader labeled, responsive, and do not signal success
  solely through color.
- Test strategy: BFF/OIDC and allowlist unit tests; API contract/UI component
  tests for request mapping and error responses; extend the existing
  production-HTTP Alba coverage rather than replacing it (the implementation
  plan records 44/44 production HTTP cases across all five contexts); then real-browser
  end-to-end tests for PKCE/session, both-bank role gates, a synthetic
  Party→Product→Account flow, idempotent replay, projection lag and Finance
  `isCurrent` display. Existing production HTTP tests cover all five context
  surfaces but do not validate this future browser UI or its auth flow.
- Capture only sanitized, synthetic demo screenshots/video after the approved
  portal exists. The existing E10 request-file walkthroughs remain the manual
  fallback until this browser coverage passes.

## Approval questions

1. Approve the recommended .NET BFF + React/TypeScript hosting shape, or select
   the direct SPA alternative?
2. Approve a separate local Keycloak portal client, new callback/logout URLs
   and a new Aspire HTTP port, keeping `core-banking-api` and the existing
   18084 helper callback unchanged?
3. Should MVP be internal-staff-only, or include customer self-service despite
   the lack of account/Party listing APIs?
4. Which task cards should be in the first staff release, and should the
   role-separated handoff include the whole Onboard → Prepare product → Open
   and fund journey? Month-end remains Development-only, prerequisite-heavy
   and limited by unavailable public receipt reads.
5. Is a manual account-ID lookup acceptable for MVP, or should a separate
   account-list/search API be designed before portal implementation?
