# Local k6 load testing

This is a **Development-only, local-run-only, opt-in** harness for this synthetic
banking sample. AppHost defaults to `LoadTesting:Enabled=false`. Enabling it
prepares local synthetic fixtures; it does **not** start measured traffic.
Never expose the load-test launcher or run it against a shared or production
environment.

## Prepare a local run

Stop any ordinary AppHost first because the local service ports are shared. Then
start the opt-in topology:

```sh
dotnet run --project src/CoreBanking.AppHost -- --LoadTesting:Enabled=true
```

For Podman, use the runtime configuration from the README:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project src/CoreBanking.AppHost -- --LoadTesting:Enabled=true
```

The flag is rejected outside Development and publish mode. Aspire prepares the
test environment in order:

1. `loadtest-tokens` obtains the selected tenant's Teller and Operations tokens
   from the local Keycloak realm.
2. `loadtest-seed` creates and verifies the small synthetic account pool. It
   exits successfully only after Party, Products, Accounts, and Finance readiness
   evidence is visible.
3. `loadtest-controller` and `loadtest-k6` start after seeding succeeds. k6
   connects to the controller and idles; **no banking request is sent until the
   explicit launch form is submitted**.

Open the Aspire dashboard and wait for `loadtest-k6` to be healthy. Use its
**Launch load test** link (or `http://localhost:7312/launch`) to start a run.
The K6 dashboard is linked from the form and exposed on port `5665`.

### Local credentials and tokens

No additional secret setup is needed with the checked-in disposable realm
imports. AppHost reads the same local fixture credential source used by
`scripts/demo/portal_history.py`; it does not print the password. Usernames are
`teller1`/`ops1` for Demo Bank and `teller2`/`ops2` for HarborCU. If you changed
those local fixture passwords, store overrides in AppHost user-secrets
(`corebanking-apphost-local-dev`) as `Parameters:loadtest-teller-password` and
`Parameters:loadtest-operations-password`. Never put passwords in command
arguments, repository configuration, or logs.

Passwords are sent only to the token-refresh executable and the controller,
which may refresh tokens before a run. They never go to the browser or k6
environment. Tokens are atomically saved to
`~/.corebanking-load-tests/tokens.json` with file mode `0600` in a `0700`
directory; token paths must be absolute, private, outside the repository, and
free of symlinks. The workflow requires x64 or arm64 Linux/macOS Unix file
permissions. Token claims are checked for tenant, issuer, API audience, role,
and expiry; this is a sanity check, not signature verification. The APIs remain
authoritative for signature and authorization checks.

Before a run, the launcher reuses the token pair only when both tokens have more
than two minutes remaining. Otherwise it refreshes and validates the pair. A
failed preflight reports that no run started and does not replace a prior token
pair. k6 receives only the short-lived access tokens required by a claimed
operation through a local, control-key-protected endpoint; they are not sent to
the launch form, output, or k6 metrics. Do not refresh tokens or restart the
preparation resources while a run is active. Keep runs within the remaining
token lifetime.

## Startup settings and seed recovery

| Setting | Default | Validation |
| --- | --- | --- |
| `LoadTesting:Tenant` | `demobank` | `demobank` or `harborcu`; one tenant per AppHost |
| `LoadTesting:SeedAccounts` | `4` | 1–32 |
| `LoadTesting:SeedSet` | Fresh `launch-<24 hex digits>` per AppHost launch | Optional 1–32 lowercase ASCII letters, digits, or hyphens; starts with a letter/digit |
| `LoadTesting:BusinessDate` | New York today on first seed | `yyyy-MM-dd`, non-default and not a future date; omitted on reruns preserves the manifest date |
| `LoadTesting:SeedWaitTimeoutSeconds` | `120` | 1–600 seconds per readiness stage |
| `LoadTesting:TokenFilePath` | `~/.corebanking-load-tests/tokens.json` | Absolute private path outside the repository |

Without an explicit `SeedSet`, each AppHost launch creates a new bounded pool,
even when its database persists. The generated seed set is fixed for that
AppHost lifetime, so retrying the seed executable resumes the same manifest.
To recover an automatic launch, copy its exact set from the `manifest=...`
line in `loadtest-seed` logs. For a database that was reset, retain old
manifests and select a fresh explicit seed set; never delete manifests, purge
business data, or choose another set to hide an ambiguous write.

Manual preparation fallbacks are available when needed:

```sh
dotnet run --file scripts/load-testing/refresh_tokens.cs -- demobank
dotnet run --file scripts/load-testing/seed.cs -- demobank --accounts 4 --seed-set local02
```

Manual refresh prompts for usernames and hidden passwords. Only
`--non-interactive` accepts the two password environment variables; it never
prompts or accepts password arguments. For custom token paths, pass
`--token-file /absolute/private/path` to both helpers. Seed output is not a
request to start load.

The seed helper uses only fixed loopback Party (`18085`), Products (`18086`),
Accounts (`18081`), and Finance (`18082`) APIs. It does not accept a URL,
currency, password, or bearer-token argument; redirects and proxy variables are
disabled. The seeder creates an approved synthetic Party, a dedicated USD
Checking product with one effective version, and accounts with a synthetic
`100.00` opening balance. It waits for authoritative account terms/status,
transactions and balance projections, directory/product labels, and the exact
balanced Finance opening journal before marking the manifest ready.

The ignored `artifacts/load-tests/seed-<tenant>-<set>.json` manifest contains
nonsecret write-ahead intents and stable retry keys. Same-set concurrent seed
runs are rejected. Reruns re-check live fixtures and projections; an old
`ready` field alone is not trusted. Known no-write eligibility rejections may
be retried while broker-fed facts arrive. Ambiguous writes, denied reads,
unknown API results, and projection timeouts stop preparation. Terms creation
has no API idempotency support and is never reposted without exact committed
read evidence. After a database reset, stale fixtures fail before new writes.
Legacy manifests remain usable during this k6 migration.

## Start a bounded workload

The launcher is the only supported way to start measured work. Select one
workload, enter its parameters, and submit the form. It is protected by
loopback/host checks, same-origin and antiforgery validation, a one-use form
ticket, bounded inputs, and a per-launch random control key shared only with
the controller and k6 resource. The internal control API is not the browser
launch API. Aspire exposes its control proxy on port `7313` so the k6
container can reach the loopback-bound controller. The proxy requires the
per-launch control key; run this topology only on a trusted local machine.

| Workload | Parameters | Completion evidence |
| --- | --- | --- |
| Deposit to Finance (closed full journey) | Amount `0.01`–`1,000.00`, at most two decimals. The launcher supplies the selected tenant, seeded account pool, and business date. | HTTP 200 transaction receipt, matching balanced Finance journal, and exactly one matching Accounts transaction projection. |
| EOD audit job (closed persistence journey) | Uses the startup tenant; amount is ignored. | HTTP 202 receipt followed by the exact tenant/job record from Finance. This measures **audit-job persistence only**, not daily accrual, settlement, or full EOD processing. |

The launcher accepts 1–10,000 logical operations and concurrency 1–32. k6
starts a fixed pool of 32 virtual users, but the controller grants work only up
to the requested concurrency and total count. Each VU waits for its operation's
business evidence before claiming another, so these are **closed-loop**
workloads, not fixed-arrival-rate capacity tests. There are no duration,
infinite, repeat, remote-worker, or native k6 launch controls in the form. No
request is dispatched until a valid launch submission.

Admission retries are capped at four attempts. HTTP 409, 5xx, and transport
failures retry with the **same idempotency key and request body**, with
50/150/400 ms backoff plus up to 25% jitter. A conflict is a clean rejection;
an exhausted 5xx or transport failure is reported as uncertain. Admission
requests have five-second deadlines. Completion observers poll for up to 30
seconds; each observer request also has a five-second deadline. Deposit
completion checks the journal's account, transaction, exact synthetic-cash and
deposit-liability lines, and zero balance, then requires exactly one matching
Accounts transaction. The deposit observer reads the full transaction
projection, so its cost increases with account history.

Readiness is a point-in-time check, not a reservation against concurrent staff
activity. Seed writes, broker/projection activity, cache warming, and opening
journals are outside measured load. Wait for readiness before running and treat
any warm-up as a separate bounded run. Reused pools accumulate transaction
history; use matching datasets/history or a fresh seed set when comparing runs.

## Observe and interpret results

- **Aspire dashboard:** resource health and preparation logs. `loadtest-k6`
  stays idle until work is explicitly queued by the launcher.
- **K6 dashboard:** `http://localhost:5665`, linked from the launch page. It
  shows VUs, request rate, HTTP failures, and latency during a run.
- **Grafana:** `http://localhost:13000`; **Prometheus:** `http://localhost:19090`.
  The Grafana dashboard tracks k6 logical operation counts and business latency,
  HTTP admission attempts, observer requests/errors, RabbitMQ backlog, and
  Wolverine inbox/outbox. Use the K6 dashboard for VUs and request-level timing.
  Missing series mean **No data**, not zero-valued success.
- On normal k6 process exit, the configured HTML summary is written to the
  ignored `artifacts/load-tests/k6/k6-summary.html`.

The custom `loadtest_operations`, `loadtest_operation_failures`,
`loadtest_business_duration`, `loadtest_http_attempts`, and observer metrics are
exported through the opt-in OTLP collector into Prometheus. k6's own HTTP metrics
remain useful for request-level timing but do not distinguish admission from
business completion. EOD `audit_persisted` is not full end-of-day processing.
RabbitMQ ready means awaiting delivery; unacked means delivered but not
acknowledged. Neither is proof of durable inbox handling or business completion.

The AppHost adds the metrics-only collector and Grafana/Prometheus containers
only when load testing is enabled. This does not route banking traces or logs
through that collector. It is a local diagnostic view, not a calibrated
benchmark: the generator, observers, SUT, collector, and broker share the same
machine. Keep code, dataset, tenant, request count, concurrency, and telemetry
configuration fixed when comparing runs; inspect generator resources, SUT
latency, queue backlog, and failures together.

## Verification

Focused, offline-friendly checks:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore \
  --filter 'FullyQualifiedName~LoadTesting' --nologo -v minimal
dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --no-restore --nologo -v quiet
node --test tests/CoreBanking.LoadTests.K6/load-test.test.cjs
```

These validate configuration, seed/token safety, launcher dispatch, and Aspire
resource topology. They do not prove live Keycloak signature validation,
container networking, full banking startup, measured business requests, or
performance characteristics.
