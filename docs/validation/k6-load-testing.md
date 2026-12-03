# Local native-k6 load testing

This is a **Development-only, local-run-only, opt-in** harness for the synthetic
banking sample. Normal AppHost startup sends no load. Passing
`LoadTesting:Enabled=true` explicitly opts into one finite native-k6 run after
preparation; the default run is a single deposit smoke iteration. Never target a
shared or production environment.

## Run from Aspire

For Podman:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project src/CoreBanking.AppHost -- \
  --LoadTesting:Enabled=true \
  --LoadTesting:Workload=deposit \
  --LoadTesting:Profile=stepped
```

Use `--LoadTesting:Profile=smoke` for the one-iteration profile, or
`--LoadTesting:Workload=eod` for the EOD audit-job journey. Optional settings
include `LoadTesting:Tenant=demobank|harborcu`, `LoadTesting:Amount=1.25`,
`LoadTesting:SeedAccounts=100`, `LoadTesting:SeedSet=<name>`, and
`LoadTesting:BusinessDate=yyyy-MM-dd`. `SeedSet` defaults to a fresh launch ID;
an explicit set reuses the same immutable preparation manifest on retries. Never
delete stale manifests, purge business data, or choose another seed set to hide
an ambiguous write.

The opt-in dependency graph is finite and ordered:

1. `loadtest-tokens` refreshes the selected local Teller and Operations tokens.
2. `loadtest-seed` creates and verifies the synthetic account pool and opening
   Finance journals.
3. `loadtest-final-tokens` refreshes both tokens again, requiring at least 960
   seconds of remaining lifetime.
4. `loadtest-k6` starts the configured native k6 scenario and exits when it is
   complete. No controller, launch form, claim/complete API, custom job queue,
   or idle worker is involved.

Opting into the load-test topology starts measured traffic automatically after
preparation. Opening a dashboard does not trigger a run. There is no separate launch button.
The [k6 dashboard](http://localhost:5665) is available while the test runs; Grafana is at
`http://localhost:13000`, and Prometheus at `http://localhost:19090`.

## Native scenarios and transaction-rate guard

`smoke` is one VU and one iteration. `stepped` is a native `ramping-vus`
scenario with ten successive 90-second steps:

| Step | Ramp | Hold | Target VUs |
| --- | ---: | ---: | ---: |
| 1 | 30 s | 60 s | 10 |
| 2 | 30 s | 60 s | 20 |
| 3 | 30 s | 60 s | 30 |
| 4 | 30 s | 60 s | 40 |
| 5 | 30 s | 60 s | 50 |
| 6 | 30 s | 60 s | 60 |
| 7 | 30 s | 60 s | 70 |
| 8 | 30 s | 60 s | 80 |
| 9 | 30 s | 60 s | 90 |
| 10 | 30 s | 60 s | 100 |

The ten stage pairs total exactly 900 seconds, followed by up to 30 seconds for
graceful completion of in-flight iterations. Deposit assigns VU N exclusively
to seeded account N; each VU waits so its next deposit admission is at least
500 ms after its previous admission. Thus one account is never offered more than
2 distinct deposit transactions per second, even when an iteration completes
quickly. Retries reuse the same idempotency key and request body. Observer
queries do not count as banking transactions. This is a conservative per-account
ceiling, not a fixed-arrival-rate promise or achieved-throughput target.

The default smoke seed contains four accounts. Selecting a stepped deposit
profile defaults the pool to 100 accounts; a smaller explicitly configured pool
is rejected before the first measured request. For a smoke run, lower
`LoadTesting:SeedAccounts` to one if desired. An EOD run does not assign deposit
accounts, although it still uses the selected profile's VU count.

The native thresholds fail the k6 process on any failed business journey,
dropped iterations, zero completed operations, or excessive HTTP failures.
Deposit completion requires the matching balanced Finance journal and exactly
one Accounts transaction projection. EOD completion requires HTTP acceptance
and the exact persisted tenant/job audit record. This measures **audit-job
persistence only**, not accruals, settlement, or full EOD processing.

## Authentication and local credentials

The checked-in disposable realm fixtures supply Teller/Operations credentials;
no separate secret setup is normally needed. If local fixture passwords were
changed, use AppHost user-secrets
(`corebanking-apphost-local-dev`) for
`Parameters:loadtest-teller-password` and
`Parameters:loadtest-operations-password`. Passwords are injected only into the
token preparation executables; they are not put in arguments, the browser,
metrics, logs, or k6. Never read or copy secrets from `.env` files.

Keycloak access tokens default to short lifetimes, which are not sufficient for
this run. The local realms' `core-banking-api` client explicitly uses a
30-minute access-token lifetime; other clients retain their existing lifetimes.
Aspire refreshes the tokens **after seed preparation** and refuses to start k6
unless both have at least 16 minutes remaining. k6 setup independently checks
tenant, issuer, API audience, role, and expiry before sending traffic; if startup
was delayed past that safety window, it exits without measured requests. Tokens
are kept in `~/.corebanking-load-tests/tokens.json` in a `0700` directory with a
`0600` file and are mounted read-only into the k6 container. They never enter
the dashboard, report, tags, or request metric labels. APIs remain authoritative
for signature and authorization validation.

The token source path must be absolute, private, outside the repository, and
free of symlinks. The workflow requires x64 or arm64 Linux/macOS Unix file
permissions. Token preparation and account seeding are explicit local APIs on
fixed loopback ports; redirects and proxy variables are disabled. The seed
helper waits for authoritative Party, Products, Accounts, and Finance readiness,
uses stable write-ahead intents/idempotency keys, and stops on ambiguous writes
or denied reads. Same-set retries resume the exact manifest; readiness is not a
reservation against staff activity, and repeated use accumulates transaction
history.

Manual preflight remains available and prompts for usernames and hidden
passwords:

```sh
dotnet run --file scripts/load-testing/refresh_tokens.cs -- demobank
dotnet run --file scripts/load-testing/seed.cs -- demobank \
  --accounts 100 --seed-set k6-local
dotnet run --file scripts/load-testing/refresh_tokens.cs -- demobank \
  --minimum-lifetime-seconds 960
```

These are preparation-only commands. They do not start a load test; the last
refresh ensures full-profile token coverage. Never put passwords in arguments.
For scripted use, the refresh helper's `--non-interactive` mode accepts password
environment secrets, not password arguments.

## Direct native k6 CLI

The same script can be run with an installed native k6 binary after local
services, tokens, and a seed manifest are ready. `LOADTEST_PROFILE` and
`LOADTEST_WORKLOAD` select the built-in options while retaining native k6
executors, thresholds, checks, lifecycle hooks, summary output, and CLI exit
status.

```sh
mkdir -p artifacts/load-tests/k6
LOADTEST_PROFILE=stepped \
LOADTEST_WORKLOAD=deposit \
LOADTEST_TENANT=demobank \
LOADTEST_SEED_SET=k6-local \
LOADTEST_TOKEN_FILE="$HOME/.corebanking-load-tests/tokens.json" \
LOADTEST_MANIFEST_PATH="$PWD/artifacts/load-tests/seed-demobank-k6-local.json" \
LOADTEST_ACCOUNTS_URL=http://localhost:18081 \
LOADTEST_FINANCE_URL=http://localhost:18082 \
k6 run --summary-export artifacts/load-tests/k6/k6-summary.json \
  tests/CoreBanking.LoadTests.K6/load-test.js
```

`LOADTEST_PROFILE=smoke` or `LOADTEST_WORKLOAD=eod` selects the other built-in
cases. Direct runs remain restricted to allowlisted local endpoint names and
ports. The token file must be refreshed with at least the required remaining
lifetime before running. Native options can also be supplied with ordinary k6
CLI flags when compatible with the script's selected scenario; the exact
stepped profile is encoded in its native `ramping-vus` stages.

## Results and observability

- **Aspire dashboard:** preparation resource logs and finite k6 resource status.
- **K6 dashboard:** VUs, iteration progress, checks, request rates, and HTTP
  latency during the run.
- **HTML dashboard export:** `artifacts/load-tests/k6/k6-<tenant>-<seed-set>-dashboard.html`.
- **JSON summary:** `artifacts/load-tests/k6/k6-<tenant>-<seed-set>-summary.json`. The native CLI
  summary and threshold result are also emitted by k6; a failed threshold
  produces a non-zero process exit.
- **Grafana / Prometheus:** k6 and SUT OTLP metrics on the local metrics-only
  collector. The k6 HTTP panels show request counts over the selected time range
  and requests per second, split between banking admissions and completion
  observers. Counts are approximate because Prometheus extrapolates between
  scrapes; the k6 summary contains exact run totals. `loadtest_operations` and
  `loadtest_business_failures` represent logical outcomes;
  `loadtest_banking_requests` counts deposit admission attempts (including
  same-key retries); `loadtest_http_attempts` separates admission outcomes;
  `loadtest_observer_requests`/`errors` expose completion-read overhead; and
  `loadtest_auth_checks` records preflight checks. k6 HTTP metrics carry bounded
  `traffic_role` tags (`banking`, `observer`, `preflight`); there is no control
  polling traffic. Token preparation itself is outside k6 metrics and is visible
  in Aspire resource logs.

Grafana's **Workflow completion time (end to end)** graph shows median, p95,
p99, and average duration for successful journeys over rolling five-minute
windows. With Workflow set to `deposit`, timing starts before the first deposit
POST and ends when both the balanced Finance journal and Accounts transaction
are visible. This includes retries, observer requests, and 250 ms polling
intervals; it is not just HTTP response or handler execution time. Percentiles
are histogram estimates. Failed journeys are excluded and shown separately.

Grafana's **RabbitMQ queue depth (messages)** panel shows waiting (ready) and
unacknowledged message counts, with current and peak values in its legend.
Acknowledgement and redelivery rates appear in a separate panel in messages/sec,
so increasing throughput cannot be mistaken for growing backlog. These broker
panels cover both workload queues across tenants, independent of the dashboard's
tenant/workflow selectors.

Grafana also shows **PostgreSQL server connections**, including Wolverine's
server-wide connection budget, and **Marten events appended per second** by
service for the selected tenant. The connection gauges are server-wide and are
not filtered by tenant or workflow; event rates include all workflows for the
selected tenant. These are not database SQL latency, lock, cache, or total
transaction statistics; those require additional PostgreSQL instrumentation.

The **PostgreSQL database size** graph samples `pg_database_size` every 30
seconds for each non-template, connectable database. It includes database tables
and indexes, but not shared WAL, and is not filtered by tenant or workflow.
The load-testing collector uses the local disposable Postgres administrator
credential to run this read-only query; it is supplied via a secret parameter,
not embedded in the collector configuration. Restart the AppHost after enabling
this collector configuration.

This is a local diagnostic harness, not a calibrated benchmark: the generator,
observers, services, broker, telemetry collector, and database share one
machine. Full transaction-history observer reads grow with account history.
Interpret achieved throughput with VUs, SUT latency, observer rates, RabbitMQ
backlog, Wolverine inbox/outbox, and failures together. Missing metric series
mean **No data**, not zero-valued success.
The failed-operations and observer-error series are created only after an error
is recorded, so **No data** can also mean no errors have occurred; check the
other live panels and the k6 summary rather than assuming success.

The web dashboard serves the running test; it is not a permanent report server.
After the container exits, open the exported HTML file locally. Very short smoke
runs may not produce an HTML dashboard because k6 has insufficient samples;
the JSON summary and console threshold results remain available.

## Focused verification

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore \
  --filter 'FullyQualifiedName~LoadTesting' --nologo -v minimal
dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --no-restore --nologo -v quiet
node --test tests/CoreBanking.LoadTests.K6/load-test.test.cjs
```

These validate options, seed/token safety, finite scenario shape, account
allocation and pacing, and Aspire resource topology. They do not replace a live
Keycloak/service integration run or establish throughput capacity.
