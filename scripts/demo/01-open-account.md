# 01 — Open one synthetic account

Use [the request file](01-open-account.http) with the VS Code REST Client
extension. This is a **manual, response-gated walkthrough**, not an unattended
runner: send one request at a time in order, inspect its response, and never
use “Send All”. No real people, funds, identity evidence, or compliance claims.
The file creates Party/product/account state only; it does not provision banks.

## Before sending

- Use the already-running local AppHost and the
  [README readiness URLs](../../README.md#prerequisites-and-run). Do not start a
  competing AppHost/test host or reset shared resources. Both APIs and their
  dependencies must be ready.
- Follow the [local identity bootstrap](../../README.md#local-only-identities):
  issuer `http://localhost:18080/realms/demobank`, token endpoint
  `/protocol/openid-connect/token`, public client `core-banking-api`,
  `grant_type=password` for the local-only fixture. Obtain separate short-lived
  tokens for `teller1` (`teller`) and `ops1` (`ops`), with audience
  `core-banking-api` and `tenant_id=demobank`. Use only the disposable local
  identities; do not use production credentials.
- Supply `DEMO_TELLER_TOKEN` and `DEMO_OPS_TOKEN` through the process environment
  inherited by the REST Client extension host. Use a private credential-aware
  launcher/tool that captures token responses without printing them. Do not put
  literal tokens/passwords in terminal commands, shell history, command-line
  arguments, this file, `.http` environment files, or committed VS Code settings.
  The request file intentionally does not request or display token responses.
  The browser helper verifies login but saves no token, so it does not populate
  these variables. An existing VS Code process may not inherit a new environment.
- Set non-secret `DEMO_RUN_ID`, e.g. `e10-s2-local01`. Use 1–100 ASCII letters,
  digits or hyphens; keep it unchanged for replay. Confirm all environment
  variables resolve before sending. Tokens must remain private: do not
  export/share resolved request headers, request history, logs or screenshots
  containing Authorization. Remove credentials from the environment after use.
- Set `DEMO_PRODUCT_CODE` to a unique 2–20 character code consisting of
  uppercase letters, digits or hyphens; retain it unchanged for a replay.

Routes are deliberately fixed to `demobank`, not selectable from an untrusted
tenant header. Do not change only the route to another bank: issuer, claim and
route must agree. Teller registers Parties and opens accounts; ops manages
Products and reads Finance diagnostics. Ops cannot substitute for teller in
onboarding/opening. This new Party is not the seeded customer's `party_id`;
customer ownership demonstrations are outside this slice.

## Response gates and repeatability

Each polling gate has its **own maximum of 10 requests or 60 elapsed seconds,
whichever comes first**, including the initial request. Inspect each completed
response before sending the next. No background loop, fixed sleep, or automatic
retry is supplied. Stop when the expected state arrives; stop and investigate
when the budget expires. A timeout is not evidence that the write failed.

| Steps | Expected response and gate |
| --- | --- |
| 1–2: Party | Registration **201** includes `partyId` and `onboardingCaseId`. Named response references carry the returned ID forward. Automatic KYC needs no separate `/kyc` request. Status can briefly be **404** or **200** with `state=Pending`; require **200**, `state=Eligible`, `reasonCode=SYNTHETIC_APPROVED`. Record positive `lastUpdatedVersion` and `lastUpdatedPosition`; no fixed global position is promised. |
| 3–5: Products | Draft **201** includes `productId`. Step 4 **200** reads the aggregate directly. A fresh product has no versions: define terms once for **201**, `productVersion=1`. On replay, skip definition only after checking `retired=false`, exactly one version numbered 1, and all its terms equal step 5. Otherwise stop/use a fresh run ID. Definition is **not idempotent**: a second definition of the same effective date returns **409**, not success. |
| 6–7: Publication | Publish **200**; repeating it is a no-op. Poll **200** catalog arrays until this product's version 1 appears, published and not retired, with matching terms. Other products may already exist. The catalog is asynchronous; aggregate reads and catalog reads have different freshness. |
| 8: Accounts | `POST /api/accounts` resolves the tenant from the validated teller token; unlike Party and Products, the route has no tenant path segment. Require **201** with `id`. Even after Party/catalog gates, Accounts' local broker-fed models may lag. Only **400** with `error="An eligible onboarded party is required to open an account."` or `error="An eligible published product version matching the requested currency and business date is required."` may be retried within the bounded budget, with identical body/key. Neither failed eligibility check creates an account. |
| 9: Balance | **404** may precede **200**. Before any servicing/accrual changes, expect `currency=USD`, `status=Open`, `currentBalance=availableBalance=125.50`, `heldAmount=0`, `streamVersion=2` (opening and reference assignment), positive `projectionPosition`. Record the watermark; do not compare it to a different tenant/database's sequence. |
| 10: Finance | **404** may precede **200**. `id` and `accountId` equal the account GUID; `currency=USD`; `lines` contain `synthetic-cash` amount **125.50** and `deposit-liability` amount **-125.50**, summing to zero. This is an aggregate diagnostic, not a trial-balance projection freshness check. |

Any **401/403**, unexpected **400/404/409**, **5xx**, `Ineligible`, or exhausted
budget means **stop**, not “retry until green”. Refresh expired credentials
privately without changing the run ID/body. Inspect service readiness, projection
watermarks and durable delivery through existing diagnostics before resuming.
Do not arm development faults, restart services, purge queues or reset databases.

Party registration, product draft and account opening use separate tenant-local
idempotency keys derived from the run ID. Identical replay returns original
**201** IDs without duplicate registration/draft/opening facts; changing their
payload with the same key returns **409**. Re-send steps 1 and 3 to restore named
response references after restarting the client, inspect step 4, skip step 5
when already defined, then continue. Do not re-send downstream requests after a
failed named request. Identical account replay uses the original request's
`productVersion=1` and business date.

A new run ID creates a separate logical example without cleanup. IDs and actual
event timestamps are not fixed; only fixture inputs and intended logical
outcomes are repeatable. `asOf=2026-10-20` selects product terms by explicit bank
business date, **not** a frozen wall clock or recorded-time balance query.
Existing shared activity (servicing or scheduled accruals) can change a replayed
account's balance/version; do not assert the initial balance indefinitely or
modify shared schedules to force it. Use a fresh run ID when needed.

## Expected events and delivery

1. Party commits `PartyRegistered` and `OnboardingStarted` in separate streams
   together, queues local durable `RunSyntheticKyc` on `kyc`, then records
   `PartyScreened` / `SyntheticKycCompleted`. `OnboardingStatus` is asynchronous.
   `PartyEligibleV1` travels via Party's outbox and
   `party.events` → `accounts.party-eligibility` into Accounts' tenant-local
   eligibility document.
2. Products records `ProductDrafted`, `ProductTermsDefined`, and
   `ProductVersionPublished`; its catalog snapshot is asynchronous.
   `ProductVersionPublishedV1` travels through its outbox and
   `products.events` → `accounts.product-catalog` into Accounts' local catalog.
3. Accounts records its local `AccountOpened` with immutable terms and human
   audit provenance, and publishes the distinct integration `AccountOpened`
   through its transactional outbox.
   topic `accounts.events.v2` (key `account-opened`) → `finance.account-opened` delivers it through Finance's
   trusted-publisher durable inbox; Finance appends `GLJournalPosted` once,
   using the account GUID as journal stream ID. Accounts' balance projection
   runs asynchronously.

Messages may drain too quickly to see queued counts; zero current backlog is
not proof that no delivery occurred. Use the resulting status, account watermark
and journal, not an asserted exact queue count. No bearer token is carried in
these durable integration messages. See the [messaging matrix](../../docs/architecture/messaging.md#producerconsumer-matrix)
and existing [E2](../../docs/validation/e2-party.md),
[E3](../../docs/validation/e3-products.md), and
[E4](../../docs/validation/e4-accounts.md) evidence.

## Validation and remaining scope

2026-10-29: statically checked request JSON, routes/contracts, role policies,
idempotency behavior, response progression, queue names and relative links
against the checked-in implementation; `git diff --check` passed.
**Not executed:** the shared AppHost is running/active and execution requires
live identity/services; this task leaves it untouched. These expected outcomes
are source-backed instructions, not a new successful live run.

E10-S2 still needs EOD/month-end, recorded-time/as-of and failure/recovery
walkthroughs, reset guidance, the complete role/cross-bank/service-job demo,
and clean-start execution with CritterWatch navigation evidence.
