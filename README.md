# Core Banking — Critter Stack walking skeleton

A **synthetic-only** core banking example using .NET 10, Wolverine, Marten,
RabbitMQ, Keycloak, CritterWatch and Aspire. No real customers, funds, vendor
connections, or regulatory/compliance guarantees. This first slice supplies the
end-to-end account-opening path: authorized Accounts HTTP, an actor-attributed
Marten stream, durable RabbitMQ delivery and one balanced Finance journal.

## Prerequisites and run

- .NET SDK **10.0.401** (see `global.json`, `latestFeature` roll-forward).
- Docker, or Podman with a running machine. On macOS ARM64 this was exercised
  with the `aspire-rosetta` Podman machine and `/opt/podman/bin/podman`.
- Internet access for NuGet and first container pulls. No Aspire workload needed:
  the pinned `Aspire.AppHost.Sdk` supplies the Aspire CLI/DCP bundle.

```sh
# Podman only; omit these two exports for Docker.
export PATH="/opt/podman/bin:$PATH"
export ASPIRE_CONTAINER_RUNTIME=podman
# If needed: podman machine start aspire-rosetta

dotnet build CoreBanking.slnx
dotnet run --project src/CoreBanking.AppHost
# Alternatively, with Aspire CLI installed: aspire run
```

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
| CritterWatch | `http://localhost:18083` |
| RabbitMQ management | Open endpoint from Aspire dashboard (allocated port) |

### Local-only identities

All fixture passwords/secrets below are **public disposable demo values**, never
production credentials. AppHost parameter defaults live in its `appsettings.json`;
override them with `dotnet user-secrets set --project src/CoreBanking.AppHost
'Parameters:keycloak-admin-password' '<your-local-value>'` (similarly for
`postgres-password`, `rabbitmq-password`, `keycloak-admin-username`).

| Identity | Local password/secret | Role/use |
| --- | --- | --- |
| Keycloak `admin` | `local-admin-only` | Local admin console |
| Demo Bank `teller1` | `teller1-local-only` | `teller` in realm `demobank` |
| Demo Bank `auditor1` | `auditor1-local-only` | `auditor` in realm `demobank` |
| Harbor Credit Union `teller2` | `teller2-local-only` | `teller` in realm `harborcu` |
| Harbor Credit Union `auditor2` | `auditor2-local-only` | `auditor` in realm `harborcu` |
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
is required outside Development. There is no banking browser UI, but a public
authorization-code client with mandatory S256 PKCE supports an actual local browser
login (callback `http://localhost:18084/callback`):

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

RabbitMQ uses distinct `accounts-service`, `finance-service`, and `critterwatch`
connections, with secrets supplied by Aspire parameters (`rabbitmq-accounts-password`,
`rabbitmq-finance-password`, `rabbitmq-critterwatch-password`). RabbitMQ validates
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

## Synthetic account-to-journal demo

Accounts and Finance HTTP routes require a named-bank JWT and the least-privilege
role shown below. Every role is tenant-bound by the exact validated issuer and
canonical `tenant_id`; the realm name is never used as the business tenant id.
Accounts are synthetic USD records only, not a production KYC or funds workflow.

| Role | Account reads | Open account | Finance diagnostics / EOD |
| --- | --- | --- | --- |
| `customer` | Own `party_id` only | No | No |
| `teller` | Any account in own bank | Yes | No |
| `customer-service` | Any account in own bank (read-only) | No | No |
| `auditor` | Any account in own bank (read-only) | No | No |
| `ops` | Any account in own bank | No | EOD trigger/status and Development diagnostics |

No platform-administrator role or separate platform-admin realm is provisioned.
Any future platform administration must use an explicitly isolated realm and
policy; none of the bank roles grants platform-level access by default.

| Method and route | Authorization | Request / response |
| --- | --- | --- |
| `POST /api/accounts` or `POST /api/tenants/{tenantId}/accounts` | `teller` in that bank | `{"openingAmount":125.50,"currency":"USD","partyId":"demobank-customer-1"}` → **201** `{"id":"<uuid>"}` with `Location`; `partyId` is optional and stored on the account |
| `GET /api/accounts/{id}` or `GET /api/tenants/{tenantId}/accounts/{id}` | `customer` owning the account, or `teller`, `customer-service`, `auditor`, `ops` in that bank | **200** account summary; customer non-owner and absent account return **404**; explicit route-tenant mismatch is **403** |
| `GET http://localhost:18082/diagnostics/tenants/{tenantId}/journals/{id}` | `ops`, Development only | **200** journal with `id`, `accountId`, `currency`, `lines`, `postedAt`; **404** until asynchronously consumed |
| `POST http://localhost:18082/api/ops/eod` | `ops` in request bank | `{"tenantId":"demobank"}` → **202** `{"jobId":"<uuid>","tenantId":"demobank","accepted":true}` |
| `GET http://localhost:18082/api/ops/eod/{jobId}` | `ops` in that bank | **200** persisted EOD audit; **404** if absent or owned by another bank |

Missing or invalid JWTs return **401**. Wrong roles and explicit cross-tenant
routes return **403** before business writes. Customer ownership compares the
validated `party_id` claim to the stored `partyId`; no username or caller-supplied
header grants ownership. Unscoped account lookup never searches another bank.
`GET /ping` accepts any authenticated configured bank identity and reports its
canonical tenant.

Account opening keeps the existing defaults (`{}` is zero USD); negative
amounts, more than two decimal places, unsupported currency, and invalid `partyId`
return **400**. Both POST routes accept an optional `Idempotency-Key` header
(1–128 printable ASCII characters). Keys are scoped to the validated tenant. A
repeat with the same semantic body returns the original **201** response and
`Location`; a different body with the same key returns **409**. Invalid keys return
**400**. The key itself is not stored or logged; its digest and original account
ID are committed atomically with the account stream and outgoing event.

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
to both services. Each service validates all its required connections select the
expected named DB; missing, swapped or cross-context connections fail startup.
No business default database or on-demand tenant creation exists. The registry
does **not** assume a realm name equals its business tenant id.

To add a synthetic bank: add one complete manifest entry plus its top-level realm
export (matching tenant mapper, API audience, roles, users and service client),
then restart the disposable AppHost. Missing/partial fixtures are rejected; this
is a static development fixture workflow, not operational tenant self-service.
AppHost `AddDatabase`/readiness dependencies precede service startup; both contexts
register every provisioned mapping in `Persistence/MartenConfiguration.cs` and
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

Both banks share the `accounts.events` exchange and `finance.account-opened`
listener; each message's canonical contract/envelope tenant selects its **own**
durable tenant inbox/journal DB. Before inbox routing, Finance decorates Wolverine's
native Rabbit mapper to check the contract, registry, issuer and audit context.
Unknown/missing or inconsistent tenants are **quarantined in Finance's master
inbox**, with raw payload, original message id/type and claimed tenant preserved,
then moved to Wolverine dead-letter storage by a rejection-only handler. No
business default session is opened and no bank is substituted. This guard matters:
a handler-level policy alone runs too late for an unknown tenant's durable inbox
lookup and can otherwise stall the listener. All normal messages retain native
wire metadata and per-bank durable inbox/outbox semantics. Broker publisher trust
remains the local shared-credential boundary described above, not signed delegation.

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
[ownership table and producer/consumer matrix](docs/architecture/messaging.md).

Accounts slices include `Features/OpenAccount.cs`, `GetAccount.cs`, `Ping.cs`
and separate `OpenTenantAccount.cs` / `GetTenantAccount.cs` scoped endpoints.
Finance diagnostics live in `Features/GetJournalDiagnostics.cs`; its
`Features/RejectedBankEnvelope.cs` owns the infrastructure-only rejection handler.
The existing Finance `AccountOpenedHandler.cs` owns one integration handler.
OpenAccount uses Wolverine's built-in `Before` convention (no FluentValidation
package): invalid amounts/currency return **400 ValidationProblemDetails** with
`application/problem+json` and field-keyed `errors`. Amounts must be non-negative
with at most two decimal places; currency must have three uppercase ASCII letters
and remains limited to `USD` in this synthetic slice.

## Resource and implementation seams

- PostgreSQL hosts **seven distinct databases**: `accounts-demobank`,
  `accounts-harborcu`, `accounts-master`, `finance-demobank`, `finance-harborcu`,
  `finance-master`, `critterwatch`.
- Each context explicitly registers **both banks** from the shared registry with
  Marten `MultiTenantedDatabases(...AddSingleTenantDatabase(...))`; Aspire
  references alone do not configure tenancy. No default business database is
  configured. Unknown tenants fail closed; invalid envelopes quarantine only in
  infrastructure master storage, never a fallback bank database.
- Both business services register their internal event type and use
  `ApplyAllDatabaseChangesOnStartup()` to initialize event-store schema across
  every mapped tenant database before startup/health readiness, not on first write.
- Each service passes its **own master DB** through
  `IntegrateWithWolverine(...MainDatabaseConnectionString...)` and registers
  `AddResourceSetupOnStartup()` to initialize tenant and master message storage.
- Wolverine uses Balanced durability, durable local queues, durable inbox/outbox,
  automatic transactions and Wolverine error queues (Rabbit native DLX disabled).
  Accounts explicitly publishes `CoreBanking.Accounts.Contracts.AccountOpened`
  (pinned wire identity `CoreBanking.Contracts.AccountOpened`) to the
  `accounts.events` exchange, bound to the durable `finance.account-opened` inbox.
  Existing `accounts`/`finance` queues remain CritterWatch control queues.
- `CoreBanking.Accounts.Contracts.AccountOpened` is an Accounts-owned integration DTO, separate
  from the Accounts internal event. Finance validates contract/envelope/header
  tenant equality, allowlisted issuer, publisher/source, actor/user-name, stable
  subject and initiating role before writing. The journal stream id is the account
  id, so even a duplicate fact with a different envelope id cannot post twice.
- Both services monitor through `rabbitmq://queue/critterwatch` with unique
  `accounts` / `finance` control queues, and enable event-store exploration.
  CritterWatch has its own DB and starts before the context services.
- ServiceDefaults provides OpenTelemetry logs/metrics/traces, service discovery,
  HTTP resilience and Development-only `/health` and `/alive` endpoints.
- CritterWatch read-only monitoring starts without a license. Set optional
  `JASPERFX__LICENSEKEY` in your environment for licensed actions; do not commit it.

Versions are centrally pinned in `Directory.Packages.props`: Aspire **13.6.1**,
Keycloak hosting/authentication **13.6.1-preview.1.26506.6**, Wolverine **6.51.1**,
Marten **9.50.3**, explicit `WolverineFx.RuntimeCompilation` **6.51.1**, CritterWatch/Wolverine.CritterWatch **1.0.1**, OpenTelemetry
**1.20.0**. MessagePack **2.5.307** is transitively pinned to avoid the advisory
in the monitoring stack's older transitive dependency.

## Reset and cleanup

Stop the AppHost with Ctrl+C. All containers are session-lifetime and no durable
volumes are requested, so the next clean start recreates synthetic DBs and imports
both `realms/demobank-realm.json` and `realms/harborcu-realm.json`. Keycloak startup import reads top-level JSON exports
only and **skips an already-existing realm**; it is not reconciliation. This is
why no Keycloak data volume is used. Do not add persistent volumes without an
explicit reset/migration strategy; fixtures contain local-only credentials.

If the AppHost was forcibly terminated, use `podman ps -a` (or Docker equivalent)
to identify this AppHost's containers, then `podman rm -f <specific-container-id>`.
Do not remove unrelated containers or prune a shared runtime.

Manual evidence: [platform smoke](docs/validation/e0-platform-smoke.md) and
[account-to-journal slice](docs/validation/e0-backend-slice.md).
