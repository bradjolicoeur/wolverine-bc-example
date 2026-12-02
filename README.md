# Core Banking — Critter Stack walking skeleton

A **local demonstration** core banking example using .NET 10, Wolverine, Marten,
RabbitMQ, Keycloak, CritterWatch and Aspire. No real customers, funds, vendor
connections, or regulatory/compliance guarantees. The implemented slices cover
synthetic Party registration/KYC, effective-dated immutable Products, tenant-local account eligibility, authorized
Accounts HTTP, event-sourced account opening and servicing (deposits, withdrawals,
holds and lifecycle controls), asynchronous balance projections, recorded-time
replay, durable RabbitMQ delivery, deterministic daily interest/fee accrual with
month-end capitalization, Finance general-ledger postings and trial balance,
accounting-period close, and immutable statement revisions. These are synthetic
teaching slices, not production banking, accounting or regulatory functionality.

## Prerequisites and run

- .NET SDK **10.0.401** (see `global.json`, `latestFeature` roll-forward).
- Node.js **22+** (required by EventCatalog) and npm. The first Portal project build runs `npm ci` and
  builds its pinned React/TypeScript client; subsequent builds reuse `node_modules`.
  Install EventCatalog's dependencies once with `cd eventcatalog && npm ci` before
  starting Aspire.
- Docker, or Podman with a running machine. On macOS ARM64 this was exercised
  with the `aspire-rosetta` Podman machine and `/opt/podman/bin/podman`.
- Internet access for NuGet and first container pulls. No Aspire workload or CLI
  bundle is needed; the AppHost runs directly through the .NET SDK.

```sh
# Podman only; omit these two exports for Docker.
export PATH="/opt/podman/bin:$PATH"
export ASPIRE_CONTAINER_RUNTIME=podman
# If needed: podman machine start aspire-rosetta

dotnet build CoreBanking.slnx
dotnet run --project src/CoreBanking.AppHost
# Alternatively, with Aspire CLI installed: aspire run
```

For navigable, prepared **October 2026** statements in both banks, start fresh
Development databases with
`dotnet run --project src/CoreBanking.AppHost -- --PortalHistory:Enabled=true`.
This opt-in Python 3.9+ macOS/Linux fixture runs through public service HTTP after
readiness and gates portal startup until both statements resolve. Run it before
the interactive workflow, on/after November 1, 2026. See
[historical fixture preparation and exact-state resume](scripts/demo/06-portal-history.md).
These historical accounts are separate from newly onboarded accounts.

For slow synthetic activity across six accounts, opt in explicitly:

```sh
dotnet run --project src/CoreBanking.AppHost -- --PortalHistory:Enabled=true --DemoActivity:Enabled=true
```

After historical preparation succeeds, `demo-activity` onboards two additional
customers per bank, **SYNTHETIC Alex Rivera** and **SYNTHETIC Taylor Morgan**,
and opens a 500.00 account for each using the historical Checking product.
It rotates through these and the historical account in each bank, alternating banks,
posting deposits or
withdrawals of random amounts from $1.00–$50.00 (C$1.00–C$50.00 for HarborCU),
in one-cent increments, every 60 seconds through the authenticated Accounts API.
Retries retain the original amount and idempotency key.
Set `DemoActivity:IntervalSeconds` to 10–3600 to change the cadence. It uses the
current New York business date, checks Development preflight and account balances,
and stops with the AppHost. It refuses activity when the observed balance is
outside 100–1000 or available funds are insufficient; concurrent staff activity
can change balances between the read and post. This is disabled by default,
local Development only, and not a production workload.
Activity uses its own `.activity.json` state alongside the historical state;
keep both for the lifetime of the topology. Restart the activity executable with
the same arguments after interruption: unknown creation and transaction outcomes
retain their original request and idempotency key. A repository-local lock prevents
competing activity runners in the same checkout; do not run competing checkouts
against the same topology. The synthetic identities are reserved for
this activity; do not independently modify their accounts. Do not restart historical
preparation against a topology after drip activity: its strict fixture checks
expect the original history. Discard only your disposable topology to start fresh.

The portal is also included in `dotnet publish src/CoreBanking.Portal -c Release
-o artifacts/portal-publish`: Node.js/npm are needed **on the build machine**;
the post-client-build publish target includes `ClientApp/dist/index.html` and
its assets even when `dist` did not exist at project evaluation. Run
`dotnet CoreBanking.Portal.dll` from that output directory. Outside local
Development, configure trusted HTTPS `BankTenants` issuers and host over HTTPS;
the local HTTP realm defaults are not valid Production OIDC authorities.
Frontend regression tests: `cd src/CoreBanking.Portal/ClientApp && npm ci &&
npm test && npm run build`. With the local AppHost running, `npx playwright
install chromium && npm run test:logout` checks both-bank sign-out/role handoff
using only the local synthetic realm fixtures (no credential or token output).

Aspire 13.6.1 reads **`ASPIRE_CONTAINER_RUNTIME`** (not
`DOTNET_ASPIRE_CONTAINER_RUNTIME`). Keep it set in the shell running the AppHost.
The launch profile uses deliberately unsecured **local-development HTTP**; do not
expose this environment on a shared/public network. Aspire prints a dashboard
login link; keep the access token private.

| Resource | URL |
| --- | --- |
| Aspire dashboard | `http://localhost:15888` (use printed login link) |
| Keycloak admin / bank realms | `http://localhost:18080` / `/realms/demobank`, `/realms/harborcu` |
| Accounts authenticated ping | `http://localhost:18081/ping` |
| Accounts health | `http://localhost:18081/health` |
| Finance health | `http://localhost:18082/health` |
| Party health | `http://localhost:18085/health` |
| Products health | `http://localhost:18086/health` |
| Accruals health | `http://localhost:18087/health` |
| Staff demo portal | `http://localhost:18088` |
| CritterWatch | `http://localhost:18083` |
| EventCatalog (Development only) | `http://localhost:18089` |
| RabbitMQ management | Open endpoint from Aspire dashboard (allocated port) |

EventCatalog starts as an Aspire resource when the AppHost runs in Development.
Its npm dependencies must be installed once from `eventcatalog/`; the resource
runs its `dev` script from that directory and is available in the Aspire dashboard.
It is a local documentation/catalog server, independent of application startup,
so no banking service readiness dependency is required.

Party uses its own `party-master` Wolverine coordination database and isolated
`party-demobank` / `party-harborcu` tenant databases. Aspire creates these before
starting Party, waits for Keycloak/RabbitMQ/CritterWatch, and supplies the same
explicit two-bank registry as Accounts and Finance. Port `18084` remains reserved
for the browser-login helper; Party uses `18085`, Products uses `18086`, and the
staff portal uses `18088`. Products
has its own `products-master` coordination database and isolated `products-demobank` /
`products-harborcu` tenant databases.

### Local-only identities

All fixture passwords/secrets below are **public disposable demo values**, never
production credentials. AppHost parameter defaults live in its `appsettings.json`;
override them with `dotnet user-secrets set --project src/CoreBanking.AppHost
'Parameters:keycloak-admin-password' '<your-local-value>'` (similarly for
`postgres-password`, `rabbitmq-password`, `keycloak-admin-username`).
See the [authorization matrix](#synthetic-account-to-journal-demo) for role
permissions and [E11 identity fixtures](docs/validation/e11-identity.md) for
the complete realm fixture inventory.

| Identity | Local password/secret | Role/use |
| --- | --- | --- |
| Keycloak `admin` | `local-admin-only` | Local admin console |
| Demo Bank `teller1` | `teller1-local-only` | `teller` in realm `demobank` |
| Demo Bank `auditor1` | `auditor1-local-only` | `auditor` in realm `demobank` |
| Harbor Credit Union `teller2` | `teller2-local-only` | `teller` in realm `harborcu` |
| Harbor Credit Union `auditor2` | `auditor2-local-only` | `auditor` in realm `harborcu` |
| Demo Bank `ops1` | `ops1-local-only` | `ops` in realm `demobank`; product catalog management |
| Harbor Credit Union `ops2` | `ops2-local-only` | `ops` in realm `harborcu`; product catalog management |
| Public client `core-banking-api` | No secret | Local password-grant demo only |
| Confidential client `finance-jobs` | `local-finance-only` | `finance-jobs` service role; no human banking role |

Both banks seed users for `teller`, `customer-service`, `ops`, `auditor`, and
`customer`, plus separate `finance-jobs` and `accounts-service` service identities.
Customers carry stable `party_id` ownership claims. The full usernames, local-only
passwords, client IDs and claim contract are in [E11 identity fixtures](docs/validation/e11-identity.md).
Clients map audience
`core-banking-api`, top-level `roles` and their own canonical `tenant_id`.
Named JWT schemes `demobank` and `harborcu` independently validate exact issuer,
realm JWKS/signature, audience and lifetime. The `bank-realms` policy scheme reads
unvalidated `iss` **only to choose between these fixed validators**, never for
arbitrary discovery or authorization. Unknown/malformed tokens fail validation.

After validation, `BankTenantRegistry` derives the canonical tenant **from the
exact issuer**, requires `tenant_id` equality and a subject/display actor, then
sets an internal `core_banking_tenant` claim for Wolverine tenant sessions. Any
same-named token claim is removed first. Role/tenant authorization happens before
endpoint sessions. `/ping` returns the authenticated bank's tenant. HTTPS metadata
is required outside Development. The **staff-only demo portal** is at
`http://localhost:18088`. Aspire enables an explicit Development-only HTTP
cookie mode for that local endpoint: the session and CSRF cookies use distinct
non-`__Host` names (`corebanking.portal.dev` and `corebanking.csrf.dev`), remain
HttpOnly, and omit Secure because this endpoint is HTTP. OIDC correlation and
nonce cookies remain Secure for the `form_post` callback on trusted localhost.
Outside Development, the override is ignored: host the portal over HTTPS and
the production `__Host` cookies use `SecurePolicy.Always`. Do not expose the
local HTTP mode beyond development. Both local realms use dedicated
`core-banking-portal` public clients with authorization code + mandatory S256
PKCE and server-side ticket storage for OIDC tokens; writes require an
antiforgery token. Callbacks
are `/signin-oidc/demobank` and `/signin-oidc/harborcu`; logout callbacks are
`/signout-callback/demobank` and `/signout-callback/harborcu`. The existing
`core-banking-api` password-grant client and `core-banking-browser` helper client
are unchanged. Port `18084` remains reserved for the helper.
Sign out is a CSRF-protected **top-level POST form**, not a fetch or unsafe GET.
It clears the local ticket, navigates to the validated issuer's logout, asks
for Keycloak logout confirmation, and returns through its exact logout callback.
No `id_token_hint` is put in the URL: the request uses the portal `client_id`.
The CSP retains `connect-src 'self'` and permits form navigation only to self
and the exact configured issuer logout endpoints (no wildcard).

The [Portal usage guide](docs/portal-usage.md) covers the task-based customer,
account, money movement, Operations/Finance, statement, and presenter flows.
Names and account references are primary; IDs and technical evidence are
available behind details. The portal uses signed-session roles, explicit
review/confirm steps, bounded reads, and honest unresolved states. It does not
impersonate roles or claim that a queued command, EOD start, or stale projection
is completed work. The guide also documents the current product-preparation
request-contract blocker.

OIDC tokens remain in the server-side ticket store; the browser receives only
the environment-appropriate HttpOnly session cookie. Customers are denied
staff API routes; customer self-service is not part of this slice. See the
[portal specification](docs/plans/07-portal-read-models-and-operations-spec.md)
for route mapping, role handoffs, security boundaries and acceptance criteria.

A separate public authorization-code client with mandatory S256
PKCE supports the existing helper login (callback
`http://localhost:18084/callback`):

```sh
python3 src/CoreBanking.AppHost/scripts/browser-login.py demobank
# Sign in with teller1 / teller1-local-only; callback validates /ping, saves no token.
python3 src/CoreBanking.AppHost/scripts/browser-login.py harborcu
# Sign in with teller2 / teller2-local-only.
```

The AppHost must already be running. The helper uses only Python standard-library
modules, stops after successful validation, and never logs tokens or callback codes.
The issuer stays `http://localhost:18080/realms/<realm>` for browser and host-run APIs;
container-internal resource names are not public issuers.

RabbitMQ uses distinct `accounts-service`, `finance-service`, `party-service`,
`products-service`, `accruals-service`, and `critterwatch` connections, with secrets
supplied by Aspire parameters (`rabbitmq-accounts-password`, `rabbitmq-finance-password`,
`rabbitmq-party-password`, `rabbitmq-products-password`,
`rabbitmq-accruals-password`, `rabbitmq-critterwatch-password`). RabbitMQ validates
the native AMQP `user_id` against the connection user; consumers require the trusted
producer before tenant inbox persistence. This is not an unsigned actor header and
no expiring bearer credential is added to durable messages. Local service users have
no management/impersonation tags; the shared development vhost is not per-bank ACL
isolation. See the fixture contract for the trust boundary and validation evidence.

Both realm exports also include local-only negative-test clients
`core-banking-mismatched` (`tenant_id` is the other bank: `harborcu` from Demo Bank,
`demobank` from Harbor Credit Union) and `core-banking-unknown`
(`tenant_id=unknown-bank`). They issue correctly signed but inconsistent tokens
for the realm's teller; Accounts rejects these with **403**. They are deliberate disposable
test fixtures, never valid bank provisioning entries.

```sh
TOKEN=$(curl --fail --silent --show-error \
  http://localhost:18080/realms/demobank/protocol/openid-connect/token \
  -d grant_type=password -d client_id=core-banking-api \
  -d username=teller1 -d password=teller1-local-only \
  | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')

curl -i http://localhost:18081/ping                 # 401
curl -i -H "Authorization: Bearer $TOKEN" http://localhost:18081/ping # 200
unset TOKEN

# Finance EOD uses the narrow service client; the app validates issuer, audience, tenant and role:
curl --fail --silent --show-error \
  http://localhost:18080/realms/demobank/protocol/openid-connect/token \
  -d grant_type=client_credentials -d client_id=finance-jobs \
  -d client_secret=local-finance-only
```

Password grant is solely a disposable command-line demonstration, not a
recommended production login flow. Never put bearer tokens in messages or logs.

## Synthetic product catalog demo (non-production)

Products (`http://localhost:18086`) uses `ops` as the product-manager capability.
Reads allow ops/teller/customer-service/auditor, never customers. Products are
created explicitly by API, **not silently seeded**. Before opening an account,
create and publish a version (Python 3 extracts its returned identifier):

```sh
OPS_TOKEN=$(curl --fail --silent --show-error \
  http://localhost:18080/realms/demobank/protocol/openid-connect/token \
  -d grant_type=password -d client_id=core-banking-api \
  -d username=ops1 -d password=ops1-local-only \
  | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')
PRODUCT_ID=$(curl --fail --silent --show-error -X POST \
  http://localhost:18086/api/tenants/demobank/products \
  -H "Authorization: Bearer $OPS_TOKEN" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: demo-savings-product' -d '{"name":"SYNTHETIC Savings","productType":"Savings","friendlyCode":"DEMO-SAVINGS"}' \
  | python3 -c 'import json,sys; print(json.load(sys.stdin)["productId"])')
curl --fail --silent --show-error -X POST \
  "http://localhost:18086/api/tenants/demobank/products/$PRODUCT_ID/versions" \
  -H "Authorization: Bearer $OPS_TOKEN" -H 'Content-Type: application/json' \
  -d '{"effectiveFrom":"2026-01-01","currency":"USD","annualInterestRate":0.025,"feeRules":[{"code":"MONTHLY","amount":0}],"dayCountConvention":"Actual365","roundingPolicy":"ToEven"}'
curl --fail --silent --show-error -X POST \
  "http://localhost:18086/api/tenants/demobank/products/$PRODUCT_ID/versions/1/publish" \
  -H "Authorization: Bearer $OPS_TOKEN"
curl --fail --silent --show-error \
  'http://localhost:18086/api/tenants/demobank/products?asOf=2026-10-20' \
  -H "Authorization: Bearer $OPS_TOKEN"
unset OPS_TOKEN
```

Keep `PRODUCT_ID` for the opening example below. The friendly code must be
unique per tenant. Repeating draft with the same key and payload reuses the
product; defining the same effective date again returns 409.
Publishing is idempotent. Define/publish a **strictly later effective date** for
changed rates/fees; no update operation exists for published terms. Catalog
returns the latest published effective version per product. `asOf` is an explicit
ISO **bank business calendar date**, not an instant or server-local “today”; it
is required, so UTC/local timezone and DST never silently change selection.
Retirement (`POST .../products/{productId}/retire`) is terminal; once the projection/event catches up it removes the
product from all catalog queries and new openings.
This API is not a historical retirement ledger.

Accounts consumes `ProductVersionPublishedV1` / `ProductRetiredV1` through its
publisher-authenticated durable inbox into its own tenant-local model. Opening
requires both Party eligibility and product availability; delivery is eventual,
so briefly retry a 400 while either fact propagates. Request `productId` plus
`asOf`; omit `productVersion` to select the latest effective version, or specify
that same version explicitly. Stale/future/retired/foreign product selections
return 400. The account stores complete immutable terms (rate, fees, currency,
day-count, rounding and effective date); later versions affect **new accounts
only**. See [E3 API and validation](docs/validation/e3-products.md).

## Synthetic Party onboarding demo (non-production)

For a response-gated Party → Products → Accounts sequence with separate teller
and ops tokens, bounded polling, replay keys and expected journal/balance
results, use the [first-account walkthrough](scripts/demo/01-open-account.md)
and its [safe `.http` requests](scripts/demo/01-open-account.http).
All five E10-S2 HTTP walkthroughs have since been executed directly against
validation-owned AppHost runs. Their scoped evidence is in the
[first-account](docs/validation/e10-first-account-walkthrough.md),
[EOD](docs/validation/e10-end-of-day-walkthrough.md),
[as-of and recovery](docs/validation/e10-as-of-and-recovery-walkthrough.md),
[authorization](docs/validation/e10-authorization-walkthrough.md), and
[month-end](docs/validation/e10-month-end-walkthrough.md) reports. The
[CritterWatch navigation report](docs/validation/e10-critterwatch-navigation.md)
records a separate live UI inspection. The [fresh-clone smoke
report](docs/validation/e12-fresh-clone-smoke.md) records the documented build
and AppHost run from a clean local clone, including its CritterWatch alert and
telemetry limits. These validations do not close every E10-S2 acceptance gate;
each report states its own limits.

Party (`http://localhost:18085`) owns customer identity and simulated screening.
Names and document references are required, limited to 128 characters, and must
not contain control characters; no demo prefix is required. `DEMO-APPROVE-…`
deterministically approves; any other valid reference receives a simulated
rejection. This is a fixture, **not a KYC provider or compliance
implementation**. Teller/customer-service can register and run KYC; auditor can
only read status. All operations are issuer/tenant-scoped; customers and ops
cannot access onboarding, and cross-bank routes return **403**.

Using a Demo Bank teller token in `TOKEN` from the login example above:

```sh
curl --fail --silent --show-error -X POST \
  http://localhost:18085/api/tenants/demobank/parties \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"partyId":"11111111-1111-1111-1111-111111111111","syntheticName":"SYNTHETIC APPROVE customer1","syntheticDocument":"DEMO-APPROVE-001"}'
# 201 {partyId,onboardingCaseId}; duplicate party id -> 409.

curl --fail --silent --show-error \
  -H "Authorization: Bearer $TOKEN" \
  http://localhost:18085/api/tenants/demobank/parties/11111111-1111-1111-1111-111111111111/onboarding
# Poll until state=Eligible; async projection can briefly return Pending or 404.
# lastUpdatedVersion / lastUpdatedPosition expose projection freshness.

curl --fail --silent --show-error -X POST \
  http://localhost:18081/api/tenants/demobank/accounts \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: demo-customer1-deposit' \
  -d "{\"openingAmount\":125.50,\"currency\":\"USD\",\"partyId\":\"11111111-1111-1111-1111-111111111111\",\"productId\":\"$PRODUCT_ID\",\"asOf\":\"2026-10-20\"}"
# PartyEligible propagation is asynchronous; retry a 400 after eligibility arrives.
```

Registration also accepts `Idempotency-Key` with the same printable-ASCII length
rules as Accounts: the same key/body returns the original **201**, while reuse
with a different body returns **409**; only hashes are persisted.

`POST /api/tenants/{tenantId}/parties/{partyId}/kyc` returns **202** for an existing
party (**404** if absent); repeating screening is a no-op after its final decision.
To demonstrate rejection, register a different GUID with `DEMO-REJECT-001`:
status becomes `Ineligible` / `SYNTHETIC_REJECTED`, and account opening remains
**400**. Party and OnboardingCase are separate event streams committed together;
screening uses Wolverine aggregate workflow and durable local messaging. The
`OnboardingStatus` projection runs asynchronously through Marten's daemon for
both tenant databases. `PartyEligibleV1` / `PartyIneligibleV1` go through Party's
transactional outbox and Accounts' authenticated durable inbox, with no synthetic
name, document, or evidence in the integration payload. Only the tenant-local Party and Products
read models authorize account opening, never request fields or customer claims.
Customer fixture claims align with explicit GUIDs above (`customer1`) and
`22222222-2222-2222-2222-222222222222` (`customer2`); registration is explicit,
not a production seed process. See [E2 API surface](docs/validation/e2-party.md).

### Party-owned synthetic profiles

Registration also accepts an optional `profile` object; the minimal payload above
is unchanged. Profiles belong **only to Party**, in a mutable Marten document in
that bank's Party database, committed with registration and its outbox. They never
enter Party/onboarding event payloads, Wolverine commands, Rabbit contracts,
Accounts, or diagnostic responses. Keycloak still owns authentication; profile
names/contacts never change login identities or `party_id` claims.

Example optional profile (send fictional data only):

```json
{
  "kind": "person",
  "legalName": "SYNTHETIC Alex Example",
  "preferredName": "Alex",
  "addresses": [
    { "type": "mailing", "line1": "42 Fiction Avenue", "city": "Example City", "country": "US" }
  ],
  "contacts": [
    { "type": "email", "value": "alex@example.com" },
    { "type": "phone", "value": "SYNTH-PHONE-ABCDEFGH" }
  ],
  "taxIdentifiers": [
    { "type": "SSN", "country": "US", "value": "SYNTH-US-SSN-ABCDEF12" }
  ]
}
```

- `kind`: `person` (optional `preferredName`) or `organization` (optional
  `tradingName`); both require a nonblank `legalName` of at most 200 characters.
- Up to 10 addresses: `residential`, `mailing`, `registered`, or `business`;
  `line1`, `city`, uppercase two-letter `country` required; `line2`, `region`,
  `postalCode` optional. Countries are syntax-checked, not address-verified.
- Up to 10 contacts: syntactically valid email addresses at any domain or phone
  numbers using digits and common separators. Existing `SYNTH-PHONE-` fixtures
  remain accepted, but are not required.
- Up to five unique country/type tax identifiers. Person: US/SSN, CA/SIN,
  GB/NINO; organization: US/EIN, CA/BN, GB/UTR. Values are nonblank, at most
  40 letters, digits, spaces or hyphens; no synthetic marker is required.
  Masked values are rejected. Responses contain **only** `maskedValue`,
  e.g. `US-SSN-****6789`, never the submitted `value`; values of four or fewer
  characters are fully masked. This is syntax validation, not tax verification.
- `GET /api/tenants/{tenantId}/parties/{partyId}/profile`: teller,
  customer-service, auditor; customers may read only their validated `party_id`
  (non-owner **403**). Missing profile **404**. `ops` has no access.
- `PUT` on that same route: teller/customer-service only, body
  `{"profile":{...}}`, full replacement, **200** masked profile. Omitted
  collections become empty; omit/clear tax collections to remove identifiers.
  Supply original values when retaining identifiers, not masked read values.
  Missing Party **404**; invalid profile **400** without partial writes.
  Wrong bank/role **403**, no token **401**.

Registration idempotency includes the profile; replay never overwrites later
edits. Profile changes do not rerun KYC or change eligibility. This intentionally
small model has no profile history, verification, beneficial ownership, uniqueness
registry, field encryption, or concurrency/version API (replacement is
last-write-wins). Raw identifiers exist only in the Party document;
masking is an API boundary, not encryption. This remains a local example, not a
production identity or financial service.

## Synthetic account-to-journal demo

Accounts, Accruals and Finance HTTP routes require a named-bank JWT and the least-privilege
role shown below. Every role is tenant-bound by the exact validated issuer and
canonical `tenant_id`; the realm name is never used as the business tenant id.
Accounts use synthetic USD/CAD/EUR amounts only; this is a teaching example, not
a production KYC, accounting or funds workflow.

| Role | Account reads | Open account | Finance diagnostics / EOD |
| --- | --- | --- | --- |
| `customer` | Own `party_id` only | No | No |
| `teller` | Any account in own bank | Yes | No |
| `customer-service` | Any account in own bank (read-only) | No | No |
| `auditor` | Any account in own bank (read-only) | No | Trial balance, closed periods, and statements |
| `ops` | Any account in own bank | No | Finance reads; EOD, accrual, period-close and statement triggers; Development diagnostics |

No platform-administrator role or separate platform-admin realm is provisioned.
Any future platform administration must use an explicitly isolated realm and
policy; none of the bank roles grants platform-level access by default.

| Method and route | Authorization | Request / response |
| --- | --- | --- |
| `POST /api/accounts` or `POST /api/tenants/{tenantId}/accounts` | `teller` in that bank | `{"openingAmount":125.50,"currency":"USD","partyId":"11111111-1111-1111-1111-111111111111","productId":"<published-product-uuid>","asOf":"2026-10-20"}` → **201** `{"id":"<uuid>"}` with `Location`; `partyId` is required, must have a Party-approved eligibility fact in this tenant, and is stored on the account |
| `GET /api/accounts/{id}` or `GET /api/tenants/{tenantId}/accounts/{id}` | `customer` owning the account, or `teller`, `customer-service`, `auditor`, `ops` in that bank | **200** account summary including `terms` snapshot and `businessDate`; customer non-owner and absent account return **404**; explicit route-tenant mismatch is **403** |
| `POST /api/accounts/{id}/deposits` or `/withdrawals` | `teller` in that bank | Positive two-decimal `amount`, account `currency`, and explicit `businessDate`; requires `Idempotency-Key`; appends a transaction event and publishes its stable source-event id |
| `POST /api/accounts/{id}/holds` | `teller` in that bank | `holdId`, `amount`, `currency`, and `businessDate`; requires `Idempotency-Key`; a hold cannot exceed available funds |
| `POST /api/accounts/{id}/holds/{holdId}/release` | `teller` in that bank | `currency` and `businessDate`; requires `Idempotency-Key`; releases the active hold |
| `GET /api/accounts/{id}/balance` | Account-read roles in that bank | Current/available balances, lifecycle state, stream version and asynchronous projection position |
| `GET /api/accounts/{id}/balance?asOfTimestamp=<ISO-8601>` | Account-read roles in that bank | Replays through the inclusive Marten recorded-event timestamp and returns the last included timestamp and event watermark; this is not a business-date query |
| `GET /api/accounts/{id}/transactions` | Account-read roles in that bank | Asynchronously projected transactions with stream versions and projection positions |
| `POST /api/accounts/{id}/freeze`, `/unfreeze`, `/dormancy`, `/reactivate`, or `/close` | `teller` in that bank | `reasonCode` and `businessDate`; requires `Idempotency-Key`; close requires zero balance and no active holds |
| `GET http://localhost:18082/diagnostics/tenants/{tenantId}/journals/{id}` | `ops`, Development only | **200** journal with `id`, `accountId`, `currency`, `lines`, `postedAt`; **404** until asynchronously consumed |
| `POST http://localhost:18082/api/ops/eod` | `ops` in request bank | Requires `Idempotency-Key`; `{"tenantId":"demobank"}` → **202** `{"jobId":"<uuid>","tenantId":"demobank","accepted":true}` |
| `GET http://localhost:18082/api/ops/eod/{jobId}` | `ops` in that bank | **200** persisted EOD audit; **404** if absent or owned by another bank |

Missing or invalid JWTs return **401**. Wrong roles and explicit cross-tenant
routes return **403** before business writes. Customer ownership compares the
validated `party_id` claim to the stored `partyId`; no username or caller-supplied
header grants ownership. Unscoped account lookup never searches another bank.
`GET /ping` accepts any authenticated configured bank identity and reports its
canonical tenant.

Account opening defaults the amount to zero USD, but always requires an eligible
`partyId`, published `productId` and explicit `asOf` business date. The optional
`productVersion` must be the latest effective version at that date. Negative amounts, more than two decimal places, unsupported currency,
and missing, unknown, rejected or foreign-tenant `partyId` return **400** with no account. Both POST routes accept an optional `Idempotency-Key` header
(1–128 printable ASCII characters). Keys are scoped to the validated tenant. A
repeat with the same semantic body returns the original **201** response and
`Location`; a different body with the same key returns **409**. Invalid keys return
**400**. The key itself is not stored or logged; its digest and original account
ID are committed atomically with the account stream and outgoing event.

Account postings append immutable events and use decimal amounts with two
fractional digits for this synthetic USD/CAD/EUR example. The balance and
transaction endpoints are asynchronous projections, so their stream version and
projection position show how current the returned data is. `asOfTimestamp`
replays Marten's recorded event timestamps; it does not replay by
`businessDate`. Late postings and corrections are additional events and do not
rewrite prior recorded-time results. Freeze, dormancy, unfreeze, reactivation and
close append reason-coded lifecycle events without erasing prior postings. See
[money semantics](docs/architecture/money-semantics.md) for the timestamp,
business-date and correction policy.

The ops EOD route obtains a realm-specific `finance-jobs` client-credentials
token, validates issuer, audience, expiry, service role and tenant, then emits a
durable job without forwarding the token. Finance records both the authenticated
service actor and the initiating ops user separately; `GET /api/ops/eod/{jobId}`
reads the tenant-scoped audit stream. Account-opened messages use the
broker-validated native AMQP `user_id` (`accounts-service`) as transport
provenance. Audit headers are context only; no human role claims or bearer tokens
are forwarded. See [E11 identity validation](docs/validation/e11-identity.md)
for exact fixtures and the full access/provenance test matrix.

Finance posts signed lines `synthetic-cash: +125.50` and
`deposit-liability: -125.50`, summing to zero. Zero-opening accounts still produce
a two-line zero journal. Marten metadata uses opt-in username, headers, correlation
and causation; bearer credentials are never persisted.

### Synthetic accrual, close and statement demo (non-production)

Accruals runs for provisioned bank tenants using each account's immutable product
terms. Interest uses the stored Actual365 or Actual360 convention; fees use the
configured fixed synthetic fee rules. Amounts use the product's ToEven or
AwayFromZero rounding policy and two decimal places. Daily runs are keyed by
tenant, business date, product/version and currency, checkpoint results before
dispatch, and resume posting acknowledgements without creating duplicate account
transactions. Accounts publishes the committed accrual facts; Finance posts
balanced journal entries and updates its own asynchronous trial-balance
projection. This does not move funds or represent a bank's authoritative books.

The demo business calendar is every calendar day in `America/New_York`, with a
17:00 daily cutoff and a 17:05 month-end schedule on dates 28–31 (only the
calendar month's final day starts capitalization). There is no holiday
adjustment. Durable recurring schedules are configured by the Accruals service;
the daily operations endpoint below is available for a synthetic run. Month-end
capitalization normally runs on schedule. In Development only, Accruals also
maps the operations-authorized explicit-date
`POST /api/dev/tenants/{tenantId}/accruals/month-end` used by the local
synthetic walkthrough; this route is absent outside Development and is not a
general-purpose production trigger.

Using an `ops` token in `OPS_TOKEN` for the named bank, trigger an explicit
business date at or after the account's opening date:

```sh
curl --fail --silent --show-error -X POST \
  http://localhost:18087/api/tenants/demobank/accruals/daily \
  -H "Authorization: Bearer $OPS_TOKEN" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: demo-daily-20261020' \
  -d '{"businessDate":"2026-10-20","timeZoneId":"America/New_York","runKey":"demobank:2026-10-20:Daily:calc-v1","calculationVersion":1}'
# 202 {runKey,status:"queued"}; completion is asynchronous.
```

The run must use the stable business key shown for that tenant, date, run type
and calculation version. Each process POST also requires a separate HTTP admission
key. Reusing an admission key with the same payload replays its acceptance;
use a fresh admission key with the same business payload to exercise downstream
stable-key replay. A different business key cannot silently recalculate a
completed date/product batch. Delivery and projections are
asynchronous, so allow them to catch up before inspecting Finance.

### Development-only failure/recovery walkthrough

The repeatable one-shot faults are disabled by default. To expose the protected
controls, start the local AppHost with `DemoFaults__Enabled=true` in a
Development environment. Do not enable this switch in a shared or production
deployment:

```sh
DemoFaults__Enabled=true PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project src/CoreBanking.AppHost
```

With an `ops` token for `demobank` in `OPS_TOKEN`, arm one failure for the next
EOD request for that bank, then submit the regular EOD request:

```sh
curl --fail --silent --show-error -X POST http://localhost:18082/api/dev/faults/eod \
  -H "Authorization: Bearer $OPS_TOKEN"
curl --fail --silent --show-error -X POST http://localhost:18082/api/ops/eod \
  -H "Authorization: Bearer $OPS_TOKEN" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: demo-eod-fault' \
  -d '{"tenantId":"demobank"}'
```

Poll `GET /api/ops/eod/{jobId}` from the `202` response until it returns the
persisted run. `GET /api/dev/faults/eod` shows the one-shot counter. The
development log records the injected failure without logging the job, tenant,
actor, or financial data; Wolverine retries the durable `finance.eod` message
with bounded cooldowns. The EOD endpoint currently records an accepted job
audit event; it does **not** orchestrate accruals or expose a multi-step EOD
workflow status.

For an existing synthetic account and an explicit valid business date, arm the
matching daily run before submitting it. The control is tenant/date/run-key
scoped, so a recurring run or another bank's job cannot consume it:

```sh
BUSINESS_DATE=2026-10-27
curl --fail --silent --show-error -X POST \
  http://localhost:18087/api/dev/faults/accruals/daily \
  -H "Authorization: Bearer $OPS_TOKEN" -H 'Content-Type: application/json' \
  -d "{\"businessDate\":\"$BUSINESS_DATE\"}"
curl --fail --silent --show-error -X POST \
  http://localhost:18087/api/tenants/demobank/accruals/daily \
  -H "Authorization: Bearer $OPS_TOKEN" -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: demo-daily-fault' \
  -d "{\"businessDate\":\"$BUSINESS_DATE\",\"timeZoneId\":\"America/New_York\",\"runKey\":\"demobank:$BUSINESS_DATE:Daily:calc-v1\",\"calculationVersion\":1}"
```

The synthetic account must be open by that date and have an effective product
with a positive accrual. The fault is injected before the handler writes batch
events; the same durable message then retries. Confirm the batch is posted in
the Accruals event store, the account transaction appears in
`GET /api/accounts/{accountId}/transactions`, and the Finance trial-balance
response reports `isCurrent: true` with projection position at or beyond its
target. Re-submit the identical daily run key to exercise idempotent replay;
the account accrual and Finance GL journal must remain single effects.

The `finance-service` and `accruals-service` Aspire health checks report
process/readiness, not Rabbit listener state. In CritterWatch, distinguish the
`CoreBanking.Finance.Service` / `rabbitmq://queue/finance` control identity
from the business listener `finance.eod`; likewise distinguish
`CoreBanking.Accruals.Service` / `rabbitmq://queue/accruals` from its Rabbit
listener `accruals.account-events`. HTTP-triggered daily accrual also uses
Wolverine durable local processing, not a Rabbit listener. Rabbit consumer
state, Wolverine backlog/dead letters, Marten event streams, and projection
watermarks are separate observations. Rabbit-native dead-lettering is
disabled; durable Wolverine errors live in PostgreSQL. The one-shot retry
should end with completed events and no error-queue replay requirement. Do not
use or claim CritterWatch's license-gated replay actions for this walkthrough.
For verified service, durability, tenant-database, routing, event-store,
projection and read-only dead-letter navigation, see the
[CritterWatch navigation report](docs/validation/e10-critterwatch-navigation.md).
Its clean-session stream/projection empty states are not evidence about the
separate walkthrough runs.

| Method and route | Authorization | Purpose / response |
| --- | --- | --- |
| `POST /api/tenants/{tenantId}/accruals/daily` (`18087`) | `ops` in that bank | Explicit `businessDate`, `timeZoneId`, stable `runKey`, `calculationVersion`; **202** queued |
| `GET /api/finance/trial-balance` (`18082`) | `ops` or `auditor` in that bank | Finance-owned balances grouped by currency and ledger account, plus projection/event positions and `isCurrent` |
| `POST /api/finance/periods/close` (`18082`) | `ops` in that bank | `tenantId`, `periodId`, `periodStart`, `periodEnd`; **202** queued. Finance requires daily completion receipts, month-end capitalization receipts, and a fresh balanced trial balance |
| `GET /api/finance/periods/{periodId}` (`18082`) | `ops` or `auditor` in that bank | Closed-period record and event/trial-balance watermarks; absent or foreign-tenant periods return **404** |
| `POST /api/finance/statements` (`18082`) | `ops` in that bank | Tenant, statement/account/product ids and version, and period dates; **202** queued. The period must already be closed |
| `GET /api/finance/accounts/{accountId}/statements/{statementId}` (`18082`) | `ops` or `auditor` in that bank | Tenant-local statement snapshot, journal lines, revisions, event/projection watermarks and freshness |
| `POST /api/finance/statements/reissue` (`18082`) | `ops` in that bank | Statement id and bounded correction reason; appends a new revision rather than editing an issued revision |

Statement snapshots contain synthetic deposit-liability journal lines built
from Finance's own event store, and record their event and trial-balance
projection watermarks. Reissue appends an immutable correction revision. This
sample does not produce a regulated customer statement or make accounting/legal
claims. See [messaging architecture](docs/architecture/messaging.md) for the
producer/consumer and queue contracts.

## Two-bank tenancy and local provisioning

| Bank / canonical tenant | Exact realm issuer | Accounts DB | Finance DB |
| --- | --- | --- | --- |
| Demo Bank / `demobank` | `http://localhost:18080/realms/demobank` | `accounts-demobank` | `finance-demobank` |
| Harbor Credit Union / `harborcu` | `http://localhost:18080/realms/harborcu` | `accounts-harborcu` | `finance-harborcu` |

`BankTenantRegistry.DevelopmentBanks` in ServiceDefaults is the single local
provisioning manifest: canonical id, realm, exact issuer, context connection
resource names and tenant service-client id. AppHost validates matching realm
exports and their primary API/service clients **before creating resources**,
provisions each listed database, then supplies identical `BankTenants` configuration
to all five context services. Each service validates all its required connections select the
expected named DB; missing, swapped or cross-context connections fail startup.
No business default database or on-demand tenant creation exists. The registry
does **not** assume a realm name equals its business tenant id.

To add a synthetic bank: add one complete manifest entry plus its top-level realm
export (matching tenant mapper, API audience, roles, users and service client),
then restart the disposable AppHost. Missing/partial fixtures are rejected; this
is a static development fixture workflow, not operational tenant self-service.
AppHost `AddDatabase`/readiness dependencies precede service startup; each context
registers every provisioned mapping in `Persistence/MartenConfiguration.cs` and
apply all configured schema changes on startup. Accounts also checks each realm's
live discovery issuer before reporting ready. Repeated startup/schema setup is
safe; a failed provisioning/migration prevents readiness rather than falling back.

Obtain a Harbor teller token with the same public client and its own realm:

```sh
HARBOR_TOKEN=$(curl --fail --silent --show-error \
  http://localhost:18080/realms/harborcu/protocol/openid-connect/token \
  -d grant_type=password -d client_id=core-banking-api \
  -d username=teller2 -d password=teller2-local-only \
  | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')
curl -i -H "Authorization: Bearer $HARBOR_TOKEN" -H 'Content-Type: application/json' \
  http://localhost:18081/api/tenants/harborcu/accounts \
  -d '{"openingAmount":25.00,"currency":"USD"}'
# A harborcu token against /api/tenants/demobank/accounts is forbidden (403).
unset HARBOR_TOKEN
```

Both banks share the `accounts.events.v2` topic exchange. Contract-specific keys
route opening and transaction facts to their respective Finance listeners;
Accruals receives all Accounts facts through its account-event listener. Each
message's canonical contract/envelope tenant selects its **own** durable tenant
inbox and business DB. Before Finance inbox routing, Finance decorates Wolverine's
native Rabbit mapper to check the contract, registry, issuer and audit context.
Unknown/missing or inconsistent tenants are **quarantined in Finance's master
inbox**, with raw payload, original message id/type and claimed tenant preserved,
then moved to Wolverine dead-letter storage by a rejection-only handler. No
business default session is opened and no bank is substituted. This guard matters:
a handler-level policy alone runs too late for an unknown tenant's durable inbox
lookup and can otherwise stall the listener. All normal messages retain native
wire metadata and per-bank durable inbox/outbox semantics. Broker publisher trust
remains the local shared-credential boundary described above, not signed delegation.

## Development load testing

Start the Development-only DFrame harness with
`dotnet run --project src/CoreBanking.AppHost -- --LoadTesting:Enabled=true`.
Aspire automatically runs the **C# token refresh and seeder** (.NET 10; no Python
required for preparation), then
starts workers only after successful preparation. **Measured load remains manual.**
When no `LoadTesting:SeedSet` is supplied, each AppHost launch creates one fresh
seed set for its automatic preparation job; retries within that launch reuse it.
The `loadtest-seed` log's manifest path identifies the exact set for recovery. A
new launch creates a new bounded account pool even if the database persists; set
`LoadTesting:SeedSet=<name>` explicitly when you intend to reuse a pool on the same
live database. Never delete stale manifests. See the [local load-test
guide](docs/validation/dframe-load-testing.md) for credential provisioning, startup
settings, readiness logs, recovery, bounded workloads, and ledger reconciliation.

## Tests and CI

[Core Banking CI](.github/workflows/core-banking-ci.yml) restores and builds
`CoreBanking.slnx` with the SDK pinned by `global.json`, runs contracts and
Portal tests plus all CoreBanking tests across seven balanced shards and six
dedicated fresh-runner class jobs. The classes
`ProcessSlice7Tests`, `PartyProductProductionHttpTests`, `AccountTransactionTests`,
`FinanceAccrualsProductionHttpTests`, `ProductAccountOpeningTests`, and
`MonthEndCapitalizationTests` run separately to limit runner memory pressure;
all 747 tests still execute on automatic pull-request, `main` push, and manual
runs. Tests and assertions are unchanged. Node.js 22 builds the
Portal client. Restore uses nuget.org
only; no JasperFx feed credentials, repository secrets or commercial license are
required. Each job is bounded to 45 minutes.
See the [test guide and CI evidence](tests/CoreBanking.Tests/README.md#continuous-integration-e9-s2)
for commands, timeout limits and report locations.

The repository's `NuGet.Config` maps general packages to nuget.org and permits
the JasperFx, WolverineFx, Marten, and CritterWatch package families from either
nuget.org or the JasperFx feed. This overlap preserves explicit JasperFx feed
usage but does not guarantee which of those two sources supplies a package.
Other private package families must be explicitly mapped before use. The normal
sample restore needs no JasperFx credentials; configure those separately if
using private packages.

## Code conventions

Use one HTTP endpoint or message handler per file (vertical slices). Keep its
request/response DTOs, validation and related small endpoint-only types together
with the handler, typically under `Features/`. `Program.cs` only composes services,
middleware and endpoint mappings. Shared domain aggregates/events stay in domain
files; cross-context messages live in `CoreBanking.<BC>.Contracts`: **events belong
to their publisher; commands belong to their consuming/handling context**. The
five contexts are Party, Products, Accounts, Accruals and Finance (including
statements). `CoreBanking.Contracts.Abstractions` is a message-free kernel for
serialization and metadata only; internal messages remain in their service.
This supersedes the shared `CoreBanking.Contracts` convention. See the
[context map](docs/architecture/core-banking-context-map.md) for service and
infrastructure boundaries, and the [ownership table and producer/consumer
matrix](docs/architecture/messaging.md) for contract routing.

Accounts slices include `Features/Accounts/OpenAccountEndpoint.cs`,
`GetAccountEndpoint.cs`, `Features/PingEndpoint.cs` and separate
`OpenTenantAccountEndpoint.cs` / `GetTenantAccountEndpoint.cs` scoped endpoints.
Finance period, trial-balance and statement APIs live in `Features/`; the
Accruals daily trigger lives in `Features/DailyAccrual/RunDailyAccrualEndpoint.cs`.
Finance diagnostics live in `Features/GeneralLedger/GetJournalDiagnosticsEndpoint.cs`;
`Features/Messaging/RejectedBankEnvelopeHandler.cs` handles infrastructure-only rejection.
The existing Finance `AccountOpenedHandler.cs` owns one integration handler.
OpenAccount uses Wolverine's built-in `Before` convention (no FluentValidation
package): invalid amounts/currency return **400 ValidationProblemDetails** with
`application/problem+json` and field-keyed `errors`. Amounts must be non-negative
with at most two decimal places; currency must have three uppercase ASCII letters
and remains limited to `USD` in this synthetic slice.

## Resource and implementation seams

- PostgreSQL hosts separate master and per-bank tenant databases for Accounts,
  Finance, Party, Products and Accruals, plus `critterwatch` (16 databases with
  the current two-bank fixture).
- Each context explicitly registers **both banks** from the shared registry with
  Marten `MultiTenantedDatabases(...AddSingleTenantDatabase(...))`; Aspire
  references alone do not configure tenancy. No default business database is
  configured. Unknown tenants fail closed; invalid envelopes quarantine only in
  infrastructure master storage, never a fallback bank database.
- Each context service registers its internal event types and uses
  `ApplyAllDatabaseChangesOnStartup()` to initialize event-store schema across
  every mapped tenant database before startup/health readiness, not on first write.
- Each service passes its **own master DB** through
  `IntegrateWithWolverine(...MainDatabaseConnectionString...)` and registers
  `AddResourceSetupOnStartup()` to initialize tenant and master message storage.
- Wolverine uses Balanced durability, durable local queues, durable inbox/outbox,
  automatic transactions and Wolverine error queues (Rabbit native DLX disabled).
  Accounts explicitly publishes `CoreBanking.Accounts.Contracts.AccountOpened`
  (pinned wire identity `CoreBanking.Contracts.AccountOpened`) to the
  `accounts.events.v2` topic exchange with the `account-opened` key, bound only to
  Finance's durable account-opened inbox and Accruals' account-event inbox.
  Transaction facts use the separate `account-transactions` key and Finance
  inbox. Existing `accounts.events` destinations require an explicit drain/migration;
  they are not automatically purged. The `accounts`,
  `products`, `party`, `accruals`, and `finance` queues are CritterWatch control queues.
- `CoreBanking.Accounts.Contracts.AccountOpened` is an Accounts-owned integration DTO, separate
  from the Accounts internal event. Finance validates contract/envelope/header
  tenant equality, allowlisted issuer, publisher/source, actor/user-name, stable
  subject and initiating role before writing. The journal stream id is the account
  id, so even a duplicate fact with a different envelope id cannot post twice.
- All five context services monitor through `rabbitmq://queue/critterwatch` with
  unique control queues and enable event-store exploration.
  CritterWatch has its own DB and starts before the context services.
- ServiceDefaults provides OpenTelemetry logs/metrics/traces, service discovery,
  HTTP resilience and Development-only `/health` and `/alive` endpoints.
- CritterWatch read-only monitoring starts without a license. Set optional
  `JASPERFX__LICENSEKEY` in your environment for licensed actions; do not commit it.

Versions are centrally pinned in [`Directory.Packages.props`](Directory.Packages.props)
and the SDK is pinned in [`global.json`](global.json): Aspire **13.6.1**,
Keycloak hosting/authentication **13.6.1-preview.1.26506.6**, Wolverine **6.56.0**,
Marten **9.57.0**, explicit `WolverineFx.RuntimeCompilation` **6.56.0**, CritterWatch/Wolverine.CritterWatch **1.1.1**, OpenTelemetry
**1.20.0**. MessagePack **2.5.307** is transitively pinned to avoid the advisory
in the monitoring stack's older transitive dependency. Wolverine **6.56.0** is the
verified compatibility baseline exercised with CritterWatch 1.1.1; it is not a
claim that later Wolverine versions are incompatible. The Aspire Keycloak packages
remain previews; E0/E11 validate the pinned local image and browser issuer flow,
not a stable-package migration or containerized API backchannel. See the
[E15 compatibility-gate report](docs/validation/e15-compatibility-gates.md) for
evidence and the explicit limits on calendar policy, one-shot scheduling,
concurrent account writes, identity delegation, and audit retention.
Concurrent available-funds safety has not been demonstrated. This is an
accepted teaching-example limitation; concurrent withdrawal/hold race testing
is not part of the current scope, and no concurrent-safety guarantee is claimed.

## Reset and cleanup

Stop the AppHost with Ctrl+C. All containers are session-lifetime and no durable
volumes are requested, so the next clean start recreates synthetic DBs and imports
both `realms/demobank-realm.json` and `realms/harborcu-realm.json`. Keycloak startup import reads top-level JSON exports
only and **skips an already-existing realm**; it is not reconciliation. This is
why no Keycloak data volume is used. Do not add persistent volumes without an
explicit reset/migration strategy; fixtures contain local-only credentials.

To rotate a fixture password, edit its realm export and restart the AppHost
cleanly so Keycloak imports into fresh disposable realm storage; changing an
export does not update a realm that already exists. The same clean stop/start
discards local realm data. No in-place realm update or migration is provided.

If the AppHost was forcibly terminated, use `podman ps -a` (or Docker equivalent)
to identify this AppHost's containers, then `podman rm -f <specific-container-id>`.
Do not remove unrelated containers or prune a shared runtime.

Manual evidence: [platform smoke](docs/validation/e0-platform-smoke.md) and
[account-to-journal slice](docs/validation/e0-backend-slice.md).

E3 validation: effective-dated Products and account terms snapshots are complete.
The full solution builds with zero warnings/errors, contract tests pass **56/56**,
and two consecutive cold Aspire suites pass **155/155** each. See
[E3 Products evidence](docs/validation/e3-products.md) for roles, explicit business-date
semantics, eventual-consistency boundaries and cleanup evidence.
