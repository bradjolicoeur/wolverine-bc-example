# Core Banking integration tests

The Aspire fixture starts `CoreBanking.AppHost` once for the test collection and disposes it after the suite. It uses the disposable identities in `realms/*-realm.json`; credentials are loaded at runtime and are not duplicated in test source or output. The AppHost starts its own transient PostgreSQL, RabbitMQ and Keycloak resources.

On macOS with the `aspire-rosetta` Podman machine running:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj
```

Use Docker by omitting those two environment settings. Run the suite without another AppHost instance: the local issuer and service ports are fixed. xUnit v3 3.2.2 runs on .NET 10 through the Visual Studio adapter. All tests share one serialized application fixture; readiness waits and the Finance poll have bounded deadlines. The fixture honors the inherited `ASPIRE_CONTAINER_RUNTIME` setting instead of forcing Docker or Podman.

Coverage includes Accounts health, discovery issuer, anonymous/authenticated ping, tampered signature rejection, CritterWatch HTTP response, teller account creation/readback, auditor/anonymous denial, Accounts event actor/issuer/tenant metadata, and one balanced Finance journal. Database assertions use Aspire-resolved connection strings without logging credentials. E7 additions below cover HTTP idempotency, duplicate broker delivery, transient retry and error-queue replay; their live validation remains Backend-owned.

Fast identity registry checks can run without containers:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --filter FullyQualifiedName~BankTenantRegistryTests
```

An Alba project is deferred: the Accounts startup currently requires live database/broker connections before host construction, then initializes Marten resources and Wolverine transport on startup. A supported test-host override seam should replace those registrations and authentication before adding an isolated Alba host. No service source is changed by these tests.

Browser OIDC flows, expired/wrong-audience tokens and full access-matrix coverage remain future E9/E11 work. E7 retry/replay tests use the real broker and durable database state rather than an in-process tracked session. CritterWatch assertions cover the free HTTP shell only, not licensed operator actions.


## Verified E0 result (2026-10-19)

`dotnet build CoreBanking.slnx --nologo -v minimal`: **0 warnings, 0 errors**.
The Podman command above: **18 passed, 0 skipped, 0 failed** (about 20 seconds).
Final Accounts and Finance events include subject/actor metadata and nonempty causation,
with matching correlation across contexts and no persisted bearer token.
Pure Finance checks also reject unbalanced journals and mismatched tenant/issuer/publisher/actor context.

Aspire testing defaults to randomized ports. This fixture deliberately overrides
`DcpPublisher:RandomizePorts=false` to preserve the AppHost's fixed local Keycloak
issuer/Authority; otherwise token acquisition succeeds but API discovery calls the
wrong port and returns 401. Do not parallelize this suite with another AppHost.


## E1 two-bank isolation

`TenantIsolationTests` exercises the `demobank` and `harborcu` realm fixtures.
Credentials and client definitions are copied from `realms/*-realm.json` at build time;
the helper accepts a realm and optional fixture client id. Both banks must create/read
an account, produce exactly one balanced Finance journal, and write only their own
Accounts/Finance databases. The other bank's token cannot retrieve that account.
The suite also checks four distinct initialized databases, per-realm token/discovery
issuers, valid scoped reads, cross-bank/unknown scoped-route denials, and signed
mismatched/unknown tenant claims with no writes across either context or bank.
These bad-claim tokens use Backend-owned disposable realm clients, not forged JWTs.

The suite remains serialized with one shared AppHost. Coordinate its run with any
manual backend validation; do not start a second AppHost on the fixed issuer ports.
Fast `TenantProvisioningTests` also reject unknown/retired issuers, conflicting
realm/tenant mappings, missing/swapped/cross-context database configuration and
partial provisioning. Canonical tenant ids are explicitly tested independently of
realm names. Browser callbacks and tracked-session replay remain outside this suite.


`BrokerTenantIsolationTests` captures the actual typed integration envelope on a
unique durable test queue, mutates either its audit tenant header or native envelope
tenant, and republishes it through RabbitMQ to the Finance business queue. A durable
dead-letter row for that precise message id must appear, and business event counts
across all four tenant databases must remain unchanged. Rabbit management credentials
come only from the resolved app model; capture queues are deleted in `finally`.
This verifies poisoned tenant context over the broker, not cryptographic publisher
identity (the local demo still shares Rabbit credentials).


## Verified E1 result (2026-10-19)

Backend ran two consecutive fresh full-suite Podman validations after the final
source fix: **47 passed, 0 skipped, 0 failed** in each run (about 22 seconds).
Full solution build: **0 warnings, 0 errors**. Backend confirmed empty Podman
container listings between and after runs, with validation processes stopped.
Tester compiled the additions; Backend exclusively owned live execution.

`TenantSchemaReapplicationTests` additionally seeds both banks, uses the exact shared
production Marten configuration for each context, and reapplies all mapped business
schemas twice on those same live databases. After each pass it compares complete
business event/stream rows and business column/index definitions. This closes the
live-schema reapplication gap without copying schema configuration into tests;
Backend's two final fresh full runs each passed **48/48**, with zero failures/skips
(23 and 22 seconds). Build remained warning/error free. Backend confirmed empty
container and CoreBanking/DCP process checks after validation.

The broker regressions initially exposed an unknown native tenant stalling Finance
before handler dispatch instead of reaching poison storage. They were kept strict.
The source fix validates context at Rabbit ingress and quarantines rejected messages
through the service master durable inbox and a dedicated poison handler, never a
default business tenant session. Both final full runs included these regression cases.


## E7-S2 durability and audit regressions

Seven new tests share the existing serialized Aspire fixture; they do not start an
additional service host:

- `HttpIdempotencyTests` repeats the same `Idempotency-Key` and body, requires the
  original `201` response/account ID and one account stream/journal, rejects a
  changed body with `409` and no business writes, and proves the same key is
  independent in both authenticated banks (including per-bank replay).
- `BrokerDurabilityTests` captures the typed AccountOpened message emitted by the
  committed Accounts outbox on a unique Rabbit queue. It republishes the same
  source event with fresh envelope IDs and waits for each exact ID's durable inbox
  `Handled` acknowledgement before asserting the complete journal event row is
  unchanged. A routed Rabbit publish alone is not treated as processing success.
- Transient tests install a test-owned PostgreSQL trigger scoped to one fresh
  Finance stream ID. It raises SQLSTATE `40001`; a sequence counts attempts even
  when handler transactions roll back. Two failures must retry and commit on the
  third attempt. Persistent failure must exhaust bounded retries into an exact-ID
  `wolverine_dead_letters` row with no partial stream/event. After removing the
  fault, the test marks only that error row `replayable = true` using Wolverine's
  documented SQL recovery operation. The same envelope must become handled and
  commit one journal; another duplicate after replay must remain a no-op.
- `AuditPropagationTests` verifies authenticated username relay, actor/subject,
  issuer, tenant, publisher and stable `source_event_id`, plus matching correlation
  and original-envelope causation in Finance. Spoofed HTTP audit headers and an
  arbitrary nonallowlisted header must not persist. The captured wire envelope,
  both domain events and inbox/outbox/error rows in all six databases are checked
  for Authorization/bearer-token leakage, including decoding bytea envelope bodies.
  Credential assertions deliberately do not print the token on failure.

Capture queues and fault-injection SQL objects are removed in `finally`/async
disposal, including failed tests. All polling has a 90-second deadline and honors
test cancellation. See `docs/validation/e7-durability.md` for Backend's contract.
No existing assertions were weakened.

Compilation verified with `dotnet build tests/CoreBanking.Tests --nologo -v minimal`:
**0 warnings, 0 errors**. Tester did **not** run AppHost or this suite, to avoid
container/port clashes with Backend. These seven tests are written/compiled, not
yet claimed to have passed live; Backend owns coordinated execution.
