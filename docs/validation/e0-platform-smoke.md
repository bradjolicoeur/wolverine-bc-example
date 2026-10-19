# E0 Platform smoke validation — 2026-10-19

Environment: macOS arm64, .NET SDK 10.0.401, Podman machine
`aspire-rosetta`; no Docker CLI. No `JASPERFX__LICENSEKEY` was present.

## Build and launch

```sh
dotnet build CoreBanking.slnx --nologo -v minimal
# Build succeeded. 0 Warning(s), 0 Error(s).

PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project src/CoreBanking.AppHost --no-build
```

AppHost was started as a background process for the check. `dcp` process arguments
included `--container-runtime podman`, verifying that `ASPIRE_CONTAINER_RUNTIME`
selects Podman on Aspire 13.6.1. The CLI's `describe` command reported:

```text
accounts-api          Project    Running Healthy http://localhost:18081
finance-service       Project    Running Healthy http://localhost:18082
critterwatch-console   Project    Running Healthy http://localhost:18083
keycloak              Container  Running Healthy http://localhost:18080
postgres              Container  Running Healthy
rabbitmq              Container  Running Healthy
```

## Container/readiness evidence

```sh
podman ps --format '{{.Names}} {{.Image}} {{.Status}}'
```

```text
postgres-hbrqvvqf  docker.io/library/postgres:18.3          Up
rabbitmq-pkwsdyum  docker.io/library/rabbitmq:4.3-management Up
keycloak-hpvpkvgh  quay.io/keycloak/keycloak:26.6.4         Up
```

Aspire also manages a Podman tunnel-proxy helper container. Resource name suffixes
and PostgreSQL/RabbitMQ host ports change on each start.

```sh
curl --fail http://localhost:18080/realms/demobank/.well-known/openid-configuration
curl --fail http://localhost:18081/health
curl --fail http://localhost:18082/health
curl --fail http://localhost:18083/health
```

All four returned **200**. Discovery `issuer` exactly matched
`http://localhost:18080/realms/demobank`. Keycloak logs reported
`Realm 'demobank' imported`; runtime version is **26.6.4**.

## Token and endpoint evidence

Using the exact password-grant curl command in README:

- `teller1` token issued successfully: issuer matched discovery, audience
  `core-banking-api`, `tenant_id=demobank`, `roles=[teller]`.
- `auditor1` token issued successfully with `roles=[auditor]`.
- `finance-jobs` client-credentials token issued successfully; audiences include
  `core-banking-api` and Keycloak's default `account`, tenant `demobank`, no banking
  operation roles (only Keycloak's default service-account roles).
- `GET http://localhost:18081/ping` without a token: **401**.
- Same request with teller bearer token: **200**,
  `{"service":"accounts","tenant":"demobank"}`.
- Same request with a modified token signature: **401**.
- `GET http://localhost:18083/`: **200**, HTML shell (690 bytes).

No bearer token was persisted in this report. Browser/OIDC redirects are not part
of this slice. These are manual smoke checks, not the later E9 automated tests.

## Persistence and monitoring evidence

For each named database, queried `pg_tables` with `podman exec ... psql`:

```sql
select tablename from pg_tables
where schemaname not in ('pg_catalog', 'information_schema')
  and (tablename like 'wolverine%envelope%' or tablename = 'mt_events')
order by tablename;
```

```text
accounts-demobank: mt_events, wolverine_incoming_envelopes, wolverine_outgoing_envelopes
accounts-master:   wolverine_incoming_envelopes, wolverine_outgoing_envelopes
finance-demobank:  mt_events, wolverine_incoming_envelopes, wolverine_outgoing_envelopes
finance-master:    wolverine_incoming_envelopes, wolverine_outgoing_envelopes
critterwatch:      mt_events, wolverine_incoming_envelopes, wolverine_outgoing_envelopes
```

`podman exec <rabbit-container> rabbitmqctl list_queues name consumers --quiet`:

```text
critterwatch  1
finance       1
accounts      1
```

Accounts logs showed CritterWatch `RequestAgentHealthReportHandler` activity and
Wolverine tenant database agents. License-free monitoring and durable tenant/master
schema initialization both succeeded.

## Implementation fixes found by actually running

1. Aspire 13.6.1 automatically configures Keycloak TLS when a development
   certificate is available. Opt out with scoped experimental
   `WithoutHttpsCertificate()` so the local HTTP URL, issuer, token and Authority
   remain identical. AppHost allows unsecured transport in its Development profile.
2. Wolverine 6.51.1 splits runtime compilation into
   `WolverineFx.RuntimeCompilation`; reference it explicitly in the three hosts.
3. Child services need explicit Development launch profiles; otherwise health
   endpoints remain unmapped and HTTP discovery is correctly rejected outside
   Development.
4. Pin patched MessagePack 2.5.307 transitively; unpatched monitoring-stack
   dependencies produced NU1902 warnings before this pin.

## Handoff and cleanup

Backend still owns OpenAccount, integration-contract/routing decisions, Finance
journal consumption, operation role policies, canonical issuer-to-tenant registry
and route binding, and trusted message tenant/actor propagation. Tester adds
negative JWT/tenant cases and the durable end-to-end path after those handlers.

The AppHost and its child processes were stopped after validation. Session
containers (including the tunnel proxy) were removed; no persistent data volume
was configured. No changes were committed.
