# E0 Backend account-to-journal slice — 2026-10-19

All data and credentials are disposable synthetic local fixtures. No real funds,
customer data or access tokens are persisted in this report. No AppHost changes
were necessary. Tester owns the concurrent test project and solution membership.

## Build and startup

```sh
dotnet build --nologo -v minimal
# Build succeeded. 0 Warning(s), 0 Error(s).
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project src/CoreBanking.AppHost --no-build
```

AppHost ran in the background. Accounts `/health` returned **200**. All three
infrastructure containers ran: PostgreSQL, RabbitMQ and Keycloak, plus Aspire's
tunnel helper. All demo endpoints below use `localhost`, not a public network.

API behavior was exercised with signed Keycloak password-grant tokens acquired
in memory using the README's public fixture credentials:

| Request | Observed result |
| --- | --- |
| Anonymous `POST /api/accounts`, `{}` | **401**, empty body |
| Auditor `POST /api/accounts`, `{}` | **403**, empty body |
| Teller `POST /api/accounts`, `{"openingAmount":125.50,"currency":"USD"}` | **201**, `{"id":"de2958cf-ab7b-4360-9049-767fea1c5e2e"}` |
| Response `Location` | `/api/accounts/de2958cf-ab7b-4360-9049-767fea1c5e2e` |
| Teller GET that location | **200**, `{"id":"de2958cf-ab7b-4360-9049-767fea1c5e2e","openingAmount":125.5,"currency":"USD","status":"Open"}` |
| Teller negative opening amount | **400**, validation error |
| Teller GET nonexistent account UUID | **404** |
| Valid signed teller token with `tenant_id=unprovisioned-bank` | **403**, no additional account stream |

For the unknown-tenant check, only the running disposable Keycloak client's
hardcoded tenant mapper was temporarily changed via its admin API. A fresh valid
signed token was obtained, then the original mapper was restored in `finally`.
Accounts contained exactly the two successful synthetic streams afterward.
No committed realm fixture was changed by this check.

## Finance consumption and storage

Within one second the Development-only endpoint
`GET http://localhost:18082/diagnostics/tenants/demobank/journals/de2958cf-ab7b-4360-9049-767fea1c5e2e`
changed from **404** to **200**:

```json
{
  "id": "de2958cf-ab7b-4360-9049-767fea1c5e2e",
  "accountId": "de2958cf-ab7b-4360-9049-767fea1c5e2e",
  "currency": "USD",
  "lines": [
    {"account":"synthetic-cash","amount":125.5},
    {"account":"deposit-liability","amount":-125.5}
  ],
  "postedAt": "2026-10-19T19:40:11.708137+00:00"
}
```

Queried PostgreSQL using `podman exec -e PGPASSWORD=<local-fixture> <postgres-id>
psql -U postgres -d <database> -c '<query>'`:

```sql
select stream_id, type, user_name, headers, correlation_id, causation_id
from mt_events;
```

- `accounts-demobank`: `account_opened`, `user_name=teller1`, headers
  `actor=teller1`, `issuer=http://localhost:18080/realms/demobank`,
  `tenant_id=demobank`, `publisher=CoreBanking.Accounts.Api`.
- `finance-demobank`: `gl_journal_posted`, same actor, issuer, tenant and publisher,
  plus `actor_role=teller`.
- Both event rows have stream id `de2958cf-ab7b-4360-9049-767fea1c5e2e` and matching
  correlation id `7ef1a89ecdecc0468a7e3f8274ca9369`.
- Finance causation identifies the source envelope UUID. After this first smoke,
  the final audit implementation also adds stable `actor_id` (Keycloak `sub`) to
  both services, Accounts `actor_role`, and HTTP request id as Accounts causation.
  The final solution was rebuilt after those additions (0 warnings/errors);
  four isolated tenant-registry tests also passed. Tester owns the separate
  automated Aspire validation of the final implementation.
- Business and master databases remain separate; no context reads another's DB.

## Durable routing and duplicate effects

Accounts publishes the integration DTO `CoreBanking.Contracts.AccountOpened`
(version 1), not its internal event-store type, to `accounts.events`, explicitly
bound to `finance.account-opened`. CritterWatch's existing `accounts` / `finance`
control queues remain unchanged. Listeners/senders use durable inbox/outbox;
Balanced durability, automatic Marten transactions and Wolverine error queues
(Rabbit native DLX disabled) remain Platform's configuration.

A short-lived **durable** capture queue was bound to `accounts.events` through the
Rabbit management API, then a second zero-opening account was created:
`137b2feb-6e18-4f4b-8e61-706d76e2c2f6`. The captured message included native
`tenant-id=demobank`, `user-name=teller1`, `source=CoreBanking.Accounts.Api`, and
the allowlisted audit headers. The message was republished twice:

1. Same native AMQP `message_id` (durable inbox deduplication).
2. Fresh native AMQP `message_id`, same account fact (business idempotency).

Both publishes reported `routed=true`. SQL afterward:

```sql
select stream_id, count(*) as event_count from mt_events group by stream_id;
```

```text
finance-demobank:
de2958cf-ab7b-4360-9049-767fea1c5e2e  1
137b2feb-6e18-4f4b-8e61-706d76e2c2f6  1
```

Each journal's two signed line amounts summed to **zero**. The Finance tenant
`wolverine_incoming_envelopes` table contained **three Handled rows**, proving the
fresh envelope was processed without an extra journal. Accounts tenant outgoing
envelope count was **zero after delivery**. The capture queue was removed.
The account UUID is the journal stream UUID; a concurrent duplicate stream start
also conflicts at the event store rather than creating a second journal.

Rabbit `list_queues` showed `finance.account-opened` with one consumer and zero
pending messages. Note RabbitMQ 4.3 disallows nonexclusive transient queues by
default; the validation capture queue was durable and explicitly deleted.

## Security/scope and cleanup

Only the provisioned `demobank` claim and exact allowlisted validated issuer are
accepted. `teller` authorizes creation; authenticated bank actors may read.
Finance checks body/envelope/header tenant equality, issuer, actor/relayed user,
stable subject and expected publisher/source before appending. Header roles/source
are consistency assertions inside the trusted local broker boundary, **not**
cryptographic delegated-user or broker-verified per-service identity. Demo Rabbit
credentials are shared; production publisher ACLs/proof are not claimed.

Banking endpoints and the unauthenticated synthetic Finance diagnostic are mapped
only in Development. The latter is not a production business/read API.

AppHost was stopped with `kill -INT <AppHost-pid>`. Its child processes exited,
`podman ps -a` was empty, and Accounts health was unreachable afterward. No
validation-owned processes/containers remained before handing runtime ownership
to Tester. All scratch capture scripts, logs and downloaded reference docs were
removed. No changes were committed.

## API references verified

- [Wolverine full LLM guide](https://wolverinefx.net/llms-full.txt): HTTP Marten
  `MartenOps.StartStream`, HTTP tenancy (`TenantId.IsClaimTypeNamed`), username
  relay, Rabbit explicit exchange binding, durable inbox/outbox and transactions.
- [Marten full LLM guide](https://martendb.io/llms-full.txt): opt-in event metadata,
  `LastModifiedBy`, `CorrelationId`, `CausationId`, `SetHeader`.
- Installed pinned 6.51.1 Wolverine and 9.50.3 Marten XML documentation plus build
  and live execution verified the exact API surface. `DeliveryOptions.Headers`
  is a read-only dictionary and uses collection initialization.

## Final automated verification (Tester handoff)

Tester subsequently ran the final implementation through the full Aspire suite:
**18 passed, 0 failed, 0 skipped** (approximately 20 seconds). Final solution build:
**0 warnings, 0 errors**. Assertions verified nonempty Accounts/Finance `actor_id`,
Accounts and Finance causation/correlation metadata, Finance `user_name=teller1`,
matching cross-context correlation and absence of bearer tokens in either event.
Pure tests additionally covered balanced/imbalanced journal application and
Finance tenant/issuer/publisher/actor/subject context mismatch rejection.

Aspire testing must set `DcpPublisher:RandomizePorts=false`: randomized ports break
the deliberately fixed Keycloak issuer/Authority used by this local topology.
Tester owns cleanup of that subsequent test run.

## Cold-start schema race fix and three-run verification

Coordinator reproduced a fresh-start `42P01: relation "mt_events" does not exist`
in the Finance journal poll. `AddResourceSetupOnStartup()` alone did not make the
previously unregistered event-store schema an eager startup dependency.

**Source fix:** both Accounts and Finance now explicitly register their internal
event type with `options.Events.AddEventType<T>()` and chain
`.ApplyAllDatabaseChangesOnStartup()` onto `AddMarten(...)`, before Wolverine
integration. Existing resource setup is retained for Wolverine persistence.
Marten's database-per-tenant documentation explicitly states that this hosted
startup migration applies all detected changes to **all configured tenant
databases**; its installed 9.50.3 XML docs state that the hosted service executes
before the rest of the application starts. Explicit event registration includes
the event-store tables in those configured changes rather than waiting for the
first message/write. A schema failure therefore prevents normal host readiness.

References verified: [Marten multi-tenancy](https://martendb.io/configuration/multitenancy.html),
[full Marten guide](https://martendb.io/llms-full.txt), installed
`MartenConfigurationExpression.ApplyAllDatabaseChangesOnStartup` and
`IMartenStorage.ApplyAllConfiguredChangesToDatabaseAsync` XML documentation.

No test polling fallback was added: `42P01` still fails the strict Finance query,
so cold-start schema regressions are not masked. Tester was notified; no `tests/`
files or AppHost changes were needed.

Validation (three consecutive independent Aspire lifecycles, each with fresh
session-lifetime containers/databases):

```sh
dotnet build --nologo -v minimal
# 0 warnings, 0 errors
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests --no-build --nologo -v minimal
# Run 1: Passed18, Failed0, Skipped0, ~19 seconds
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests --nologo -v minimal
# Run 2: Passed18, Failed0, Skipped0, ~19 seconds
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests --nologo -v minimal
# Run 3: Passed18, Failed0, Skipped0, ~19 seconds
```

`podman ps -a` was empty between each run and after run 3. Final process inspection
found no CoreBanking AppHost/service or DCP server/controller processes remaining.
Downloaded reference scratch was removed; `git diff --check` passed. No commit.

## Endpoint-per-file vertical-slice refactor — 2026-10-19

Replaced `Accounts.Api/AccountEndpoints.cs` with separate feature files:
`Features/OpenAccount.cs` (request/response + Before validator + endpoint),
`Features/GetAccount.cs` (response + endpoint), and `Features/Ping.cs`
(response + existing Minimal API mapping/handler). The aggregate and internal
event remain in `DepositAccount.cs`; shared integration facts remain in Contracts.
Finance's existing `AccountOpenedHandler.cs` remains one message handler per file;
its diagnostics mapping/handler/response moved out of Program into
`Features/GetJournalDiagnostics.cs`. Both Program files now only compose services,
middleware and endpoint mappings. Routes, success JSON, authorization and
Development-only mappings are unchanged.

Verified Wolverine's `Before` + `WolverineContinue.Result()` convention against
`https://wolverinefx.net/llms-full.txt`; no new package was required. OpenAccount
returns field-keyed **400 ValidationProblemDetails** (`application/problem+json`)
for negative/fractional-cent amounts, malformed three-letter uppercase currency,
null currency and non-USD currency. Existing nonnegative/default-zero USD behavior
is retained. Eight new authenticated integration cases assert ProblemDetails and
unchanged Accounts event count, preserving all strict existing tests.

```sh
dotnet build --nologo -v minimal
# 0 Warning(s), 0 Error(s)
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests --nologo -v minimal
# Passed26, Failed0, Skipped0 (~20 seconds)
```

Tester was notified before edits/runtime ownership. Final container/process check
confirmed no session containers or CoreBanking/DCP processes remain. No AppHost
changes, dependency changes or commits. Downloaded API-reference scratch removed.

## E1 — two-bank database isolation and issuer-derived tenant flow

Implemented E1 with a second fictional bank, Harbor Credit Union (`harborcu`),
while retaining Demo Bank's routes/users/behavior. AppHost changes are intentional
for this epic: `BankTenantRegistry.DevelopmentBanks` is the single provisioning
manifest for canonical tenant id, realm, exact issuer, each context's connection
resource and service-client id. AppHost validates complete primary API/service
realm fixtures before constructing resources, creates all four business DBs plus
two context masters and console DB, passes identical bank configuration to both
services and wires each referenced DB's readiness dependency.

`BankTenantRegistry` rejects empty/duplicate/incomplete entries and distinguishes
canonical id from realm name. `TenantDatabaseRegistry` rejects missing, swapped
and cross-context connection database mappings. Both services configure all
mapped tenant databases through their own `Persistence/MartenConfiguration.cs`,
explicit event registration, startup schema application and Wolverine resource
setup; no default business DB exists. Shared `Configure` methods allow tests to
reapply the actual production schema settings without duplicating configuration.

### Identity/HTTP behavior

- Added `realms/harborcu-realm.json`, primary clients `core-banking-api` and
  `finance-jobs`, the same realm role shape, teller2/auditor2 local-only fixtures.
- Named JWT validators `demobank` / `harborcu` have independent fixed Authorities,
  issuer/JWKS, audience, signature and lifetime validation. `bank-realms` policy
  dispatches based on unvalidated `iss` only among these preconfigured names.
  It never discovers keys from an arbitrary issuer. Malformed/unknown token
  selection falls back to a fixed validator that rejects invalid credentials.
- The authenticated principal's **validated exact issuer** selects the canonical
  tenant. `tenant_id` must match that entry; duplicate/missing issuer or tenant,
  missing subject/display actor, unknown/retired issuers fail closed. All inbound
  same-named internal tenant claims are removed; a verified
  `core_banking_tenant` claim is synthesized and used by Wolverine tenancy.
- Existing `POST /api/accounts` and `GET /api/accounts/{id}` remain unchanged.
  Added separate per-file scoped endpoints `POST /api/tenants/{tenantId}/accounts`
  and `GET /api/tenants/{tenantId}/accounts/{id}` with identical request/success
  response JSON. Role/route/claim authorization runs before endpoint sessions.
- `/ping` reports the authenticated bank. Finance's existing Development-only
  diagnostic supports both provisioned tenants and returns404 for unknown ones.
- Accounts hosted readiness verifies live discovery issuer for **each** realm;
  schema/connection/realm failures prevent startup rather than selecting a default.
- Demo Bank's deliberate local negative-test clients `core-banking-mismatched`
  and `core-banking-unknown` issue signed teller tokens with conflicting/unknown
  tenant claims. Both are rejected before reads/writes; ordinary clients unchanged.

### Rabbit ingress discovery and source fix

Two initial cold suites passed45/45 (HTTP/schema/registry tests). Real broker
negative tests then exposed a missing boundary: an unknown native Wolverine
`tenant-id` fails during durable-inbox database selection **before** a handler-level
exception policy can run. The listener stalled, subsequent legitimate journals
were delayed, and no durable poison appeared. A mapper that simply threw before
inbox dispatch also did not provide durable poison on the pinned runtime.
Neither failing test was weakened/skipped.

Finance now uses the documented `UseInterop((runtime, endpoint) => ...)` factory
to **decorate Wolverine's native Rabbit mapper**, retaining normal wire metadata.
Before inbox database routing, the guard parses `AccountOpened` and validates
contract/envelope/header tenant, provisioned issuer, actor/subject and expected
publisher/source. Invalid context is converted only to an internal
`RejectedBankEnvelope`: retain original native message id/raw payload and add
`rejected-tenant-id`, `rejected-message-type`, `tenant-rejection-reason`; clear the
native tenant solely for **infrastructure master-inbox quarantine**. A dedicated
one-handler-per-file rejection handler immediately moves it to Wolverine durable
dead-letter storage. It has no Marten session or business writes. This is not
fallback to another bank or a default business DB. Normal valid facts continue
through each bank's durable tenant inbox and journal; handler checks context again.

The two unchanged broker tests now publish fresh native envelope/account ids,
mutate either the audit tenant header or native tenant to an unprovisioned bank,
require `routed=true`, observe matching durable poison by id/reason and assert
unchanged event counts across all four business DBs. Unique durable capture queues
are deleted in `finally`. Targeted broker tests passed2/2, then full suites passed
47/47 twice before the final live-schema test was added.

### Final executable verification

Tester exclusively edited `tests/` and handed runtime ownership to Backend; no
concurrent AppHost/test processes were run. Final source and tests:

```sh
dotnet build --nologo -v minimal
# Build succeeded. 0 Warning(s), 0 Error(s).
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests --nologo -v minimal
# Final cold run 1: Passed48, Failed0, Skipped0 (~23 seconds)
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests --nologo -v minimal
# Final cold run 2: Passed48, Failed0, Skipped0 (~22 seconds)
```

Coverage includes:

- Each bank opens/reads only its account; cross-bank UUID GET does not disclose it.
  Events/journals exist only in the owner's Accounts/Finance databases, with
  issuer/tenant actor metadata and balanced signed lines.
- Both live discovery documents match their token issuers. Scoped cross-tenant
  and unknown-bank routes and valid signed conflicting/unknown tenant claims are
  denied with no writes to any bank's DB.
- All four distinct business DBs have initialized event/incoming/outgoing tables.
- Wrong/missing database mappings and incomplete bank/service entries fail closed;
  a realm name different from the canonical tenant resolves through the registry.
- Live schema repeatability: seed both banks' accounts/journals, build stores from
  the **same production Configure methods**, apply all configured DB changes
  **twice per context**, and compare full event/stream rows and business
  columns/indexes after each pass. No data/schema changes or loss occur.
- Real Rabbit invalid tenant messages reach durable poison, not a bank/default
  store, without stopping normal cross-context processing.

After each final run, `podman ps -a` was empty. Final process inspection found no
CoreBanking or DCP server/controller processes. API-reference scratch removed;
`git diff --check` passed. No commit was created.

Still deliberately out of scope: browser/OIDC callbacks, full per-realm expired/
wrong-audience negative matrix, real publisher ACL/delegation proof, dynamic
operational provisioning and standalone tracked-session/replay scenarios. Existing
local shared broker trust is unchanged; relay headers are not cryptographic proof.

Sources checked: official Wolverine full LLM guide (HTTP tenancy, Rabbit
interoperability, error policies), installed6.51.1 XML API docs, authoritative
Rabbit envelope mapper/listener source, and Microsoft's ASP.NET Core policy
scheme/JWT guidance. APIs were verified through build and live tests, not assumed.
