# Core Banking integration tests

The Aspire fixture starts `CoreBanking.AppHost` once for the test collection and disposes it after the suite. It uses the disposable identities in `realms/demobank-realm.json`; credentials are loaded at runtime and are not duplicated in test source or output. The AppHost starts its own transient PostgreSQL, RabbitMQ and Keycloak resources.

On macOS with the `aspire-rosetta` Podman machine running:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj
```

Use Docker by omitting those two environment settings. Run the suite without another AppHost instance: the local issuer and service ports are fixed. xUnit v3 3.2.2 runs on .NET 10 through the Visual Studio adapter. All tests share one serialized application fixture; readiness waits and the Finance poll have bounded deadlines. The fixture honors the inherited `ASPIRE_CONTAINER_RUNTIME` setting instead of forcing Docker or Podman.

Coverage includes Accounts health, discovery issuer, anonymous/authenticated ping, tampered signature rejection, CritterWatch HTTP response, teller account creation/readback, auditor/anonymous denial, Accounts event actor/issuer/tenant metadata, and one balanced Finance journal. Database assertions use Aspire-resolved connection strings without logging credentials. The current suite observes one journal after one request; it does not yet prove duplicate-delivery/replay idempotency.

Fast identity registry checks can run without containers:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --filter FullyQualifiedName~BankTenantRegistryTests
```

An Alba project is deferred: the Accounts startup currently requires live database/broker connections before host construction, then initializes Marten resources and Wolverine transport on startup. A supported test-host override seam should replace those registrations and authentication before adding an isolated Alba host. No service source is changed by these tests.

Second-tenant/browser OIDC flows, expired/wrong-audience tokens, tracked-session retries/replay, and full access-matrix coverage remain future E9/E11 work. CritterWatch assertions cover the free HTTP shell only, not licensed operator actions.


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
