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

## Users, tenant selection and navigation

Show the two configured demo banks (`demobank` / Demo Bank and `harborcu` /
Harbor Credit Union) as **sign-in issuer choices**, not as an authorization
claim or a trusted tenant selector. The validated issuer and its canonical
`tenant_id` determine the bank. Display the resolved bank and role from the
validated session; do not let a path, query parameter, form field or header
change the user's bank. A bank mismatch or unknown issuer must fail closed.

| Bank role | Portal affordances (API remains authoritative) |
|---|---|
| `customer` | Read only own Party profile and own accounts; no onboarding, account opening, product management or Finance operations. Account APIs deliberately return 404 for another party's account. |
| `teller` | Read same-bank accounts, register synthetic Parties, read onboarding status, and open/service accounts. |
| `customer-service` | Register/update synthetic Party profiles and read onboarding status; same-bank account reads only. |
| `ops` | Read same-bank accounts; create/manage Products; trigger Accruals daily work and Finance EOD, period close and statement issue/reissue; read EOD job and development-only journal diagnostics. |
| `auditor` | Read same-bank accounts and Party status/profile, and Finance trial balance, closed periods and statements. No write controls. |

Render only the navigation relevant to the signed-in role:

1. **Home / Demo status:** resolved bank, identity role, API readiness links,
   guided journey cards, and links to Aspire and CritterWatch consoles.
2. **Party onboarding:** synthetic registration form and onboarding state,
   including API-provided reason and projection watermarks.
3. **Products:** published catalog by explicit business date; ops-only draft,
   terms, publish and retire actions.
4. **Accounts:** opening flow and account detail/workbench with balance,
   transaction history, holds and lifecycle operations.
5. **Operations & Finance:** separate EOD acceptance, daily accrual, period
   close, statement issue/reissue, and read-only trial balance/statement views.
6. **Access denied / session:** explain reauthentication or role/bank mismatch
   without exposing claims, tokens or secrets.

There is no current account-list/search API and no Party collection/search
route in the reviewed HTTP surface. For MVP, open an account from the creation
response and let a user enter an existing synthetic account ID for a read;
do not make up list/search behavior or scan IDs. A separate account search,
party directory or customer self-service expansion is a future API/design
decision.

## Demonstration journeys

### MVP: Party to account to Finance evidence

1. Sign in to one configured bank with a role that can perform the intended
   actions. Identify the bank from the validated session, not the chosen
   selector alone.
2. Teller/customer-service registers a `SYNTHETIC ...` Party using a `DEMO-...`
   document. Read its onboarding status until the real API reports the final
   state. Show `Pending`/not-yet-projected separately from approved or rejected.
3. Ops creates and publishes an effective-dated synthetic product version;
   read the catalog for an explicitly selected `asOf` date.
4. Teller opens an account for the eligible Party and published Product with
   one stable `Idempotency-Key`. Show the returned account ID, then read the
   account balance and transaction view as their projections catch up.
5. Teller posts a deposit or hold using its own stable idempotency key and an
   explicit business date. Show the returned transaction ID, then refresh the
   account projections; do not claim the write was rolled back if a projection
   temporarily lags.
6. Ops separately requests Finance EOD acceptance and, if demonstrated,
   Accruals daily processing. Show that Finance EOD is an audit/job acceptance,
   not an orchestration of Accruals. Show Accruals' `queued` response as
   **accepted, not completed**.
7. Auditor reads trial balance and checks the API's
   `isCurrent`/journal-target watermarks before presenting it as current.
   Finance journal/projection evidence is separately owned by Finance.

### Follow-up journey: month-end and statements

Only expose month-end capitalization when the Development-only route is
available. Use the existing explicit business-date flow and preserve its stable
run key. Show Finance period close as queued until a closed-period read proves
completion; require displayed receipt/projection prerequisites and a current,
balanced trial balance before offering the close action. Statements are
immutable revisions; reissue requires a reason and must not overwrite the old
revision. This is a follow-up until end-to-end gates and the exact supported
date range are verified in the portal's runtime environment.

## Existing API mapping and response semantics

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

## Incremental delivery plan and exit gates

1. **Approve product/auth decisions.** Confirm BFF/SPA choice, new Keycloak
   client and redirect/logout contract, portal port, role-specific scope and
   local-only deployment. No implementation starts before this gate.
2. **Host and identity shell.** Add only the approved Aspire portal resource,
   same-origin session flow, allowlisted token-forwarding foundation and
   accessible role-aware shell. Exit when both bank issuers can sign in,
   sign-out/expiry works, API `401/403` remain intact, and no token appears in
   browser storage, logs or assets.
3. **Party and Product setup.** Implement the existing synthetic registration,
   onboarding status, catalog and ops-only product workflow. Exit with
   two-bank role/error coverage, visible async freshness and safe idempotent
   replays.
4. **Account workbench.** Add open, read, balance/transactions and selected
   servicing operations. Exit with ownership/tenant tests, exact decimal/date
   behavior, stable idempotency and no false completion when projections lag.
5. **Operations and Finance evidence.** Add Accruals/EOD accepted states and
   Finance trial-balance/period/statement reads. Add close/reissue controls
   only after their receipt and freshness prerequisites are proven from
   existing API contracts. Exit with `202` explicitly distinct from completed
   and auditable watermarks visible.
6. **Demo hardening.** Run documented end-to-end journeys against a disposable
   Aspire stack, add accessible error/loading/empty states, keyboard and
   responsive checks, sanitize screenshots, and document reset/replay
   limitations. Do not use the unsettled CritterWatch discrepancy as a
   business-correctness assertion.

No estimates are assigned; order reflects API/auth dependencies, not a schedule.

## Acceptance criteria and validation strategy

- A presenter can sign in as approved local roles in each bank and see the
  validated bank/role. Wrong-bank, wrong-role, anonymous and expired-session
  cases produce the existing `401/403` behavior without cross-tenant data.
- The MVP journey uses only the mapped APIs and visibly distinguishes submitted,
  accepted/queued, projected and completed states. All eventual-consistency
  waiting is bounded; no unbounded polling or repeat write occurs.
- Duplicate/replayed writes use the exact same request and key when supported;
  changed-body key conflicts remain visible. A timed-out non-idempotent request
  is never silently repeated.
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
4. Which initial staff journeys are required: Party/Product/account opening,
   servicing, daily accrual/EOD, or period-close/statements? Month-end remains
   Development-only and prerequisite-heavy.
5. Is a manual account-ID lookup acceptable for MVP, or should a separate
   account-list/search API be designed before portal implementation?
