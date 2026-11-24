# Local DFrame load testing

This is a **Development-only, opt-in** harness for this synthetic banking sample.
Measured workloads target only the local Accounts (`18081`) and Finance (`18082`) APIs. AppHost
defaults to `LoadTesting:Enabled=false`; no load is started automatically.
Do not expose these HTTP services or run this against a shared or production
environment.

## Prepare a local run

1. Stop any ordinary AppHost before starting the opt-in topology (the ports are
   shared). With the normal local AppHost prerequisites configured, launch:

   ```sh
   dotnet run --project src/CoreBanking.AppHost -- --LoadTesting:Enabled=true
   ```

   This is Development/run-only, never publish mode. The .NET 10 SDK must be on
   AppHost's executable path. **Both preparation scripts are C#; Python is not
   required for startup.** The default-disabled topology is unchanged.
   **Enabling this flag authorizes small synthetic fixture writes on your owned,
   disposable topology, not measured load.**

2. Aspire now prepares the harness automatically:

   - Healthy Keycloak and Party/Products/Accounts/Finance → dashboard executable
     **`loadtest-tokens`** runs `dotnet run --file scripts/load-testing/refresh_tokens.cs`
     to acquire this topology's teller and ops tokens.
   - Token refresh must **exit 0** → **`loadtest-seed`** runs the C# file script,
     using those same healthy APIs and the same private token file.
   - Seed must **exit 0 after all current readiness checks** → DFrame workers start
     and connect to the controller. No DFrame workload is submitted automatically.

   No additional secret setup is required for unchanged disposable realm imports:
   AppHost uses the **same checked-in local fixture credential provisioning source
   as `scripts/demo/portal_history.py`**, without printing its values. Usernames
   are `teller1`/`ops1` for Demo Bank and `teller2`/`ops2` for HarborCU.
   Passwords flow through Aspire **secret parameter references** into only the
   startup refresh executable and controller environments. The controller needs
   them for per-run refresh; passwords never go to workers, arguments, or the browser.
   No new password is hardcoded and authentication is not bypassed.
   If you changed those local fixture passwords, configure
   `Parameters:loadtest-teller-password` and
   `Parameters:loadtest-operations-password` in the AppHost's user-secrets
   (`corebanking-apphost-local-dev`) using your secure secret-input workflow.
   These override the disposable fixture source; never put password values in
   command lines, repo configuration, or logs. Missing/blank credentials, unusable
   fixtures, or failed authentication stop preparation and block workers.

   Tokens are atomically saved to `~/.corebanking-load-tests/tokens.json`
   (file **0600**, parent **0700**, Unix/macOS/Linux only, no symlink paths).
   Both must match the selected tenant's issuer/`tenant_id`, API audience, roles
   and expiry. Decoding is a sanity check; the APIs still verify signatures and
   authorization.

3. Use the **Launch load test** link on `dframe-controller` in Aspire. The launcher
   takes the selected tenant and the current deposit pool/date from startup
   configuration and the ready manifest; there is nothing to copy. If seed
   preparation fails, check **`loadtest-seed` logs in Aspire** for details.
   The seeder only uses fixed loopback Party (`18085`), Products (`18086`),
   Accounts (`18081`) and Finance (`18082`) APIs are used:

   ```text
   tenantId=demobank
   businessDate=<yyyy-MM-dd>
   accountIds=<GUID>,<GUID>,<GUID>,<GUID>
   manifest=<repository>/artifacts/load-tests/seed-demobank-launch-<generated-id>.json
   ```

   The manifest filename includes the exact seed set selected for this AppHost
   launch. Keep the `loadtest-seed` log (or its manifest path) for recovery.
   The separate deposit amount can start at `1.00`. For HarborCU, select
   `--LoadTesting:Tenant=harborcu` on AppHost. Both deposit pools deliberately
   use **USD**, irrespective of other demo products' currencies.
   **EOD audit needs only `tenantId`** as a workload input, although this opt-in
   startup always prepares the small deposit pool too.
4. Confirm the workers appear connected on the launcher before starting
   anything. Open the Aspire dashboard and check the health/readiness of the
   application resources.

### Startup settings and lifetime

Pass these after `--` on the AppHost command (or use normal AppHost configuration):

| Setting | Default | Validation |
| --- | --- | --- |
| `LoadTesting:Tenant` | `demobank` | `demobank` or `harborcu`; exactly one tenant per startup |
| `LoadTesting:SeedAccounts` | `4` | 1–32 |
| `LoadTesting:SeedSet` | Fresh `launch-<24 hex digits>` per AppHost launch | Optional explicit 1–32 lowercase ASCII letters/digits/hyphens, beginning with a letter/digit |
| `LoadTesting:BusinessDate` | New York today on first seed | `yyyy-MM-dd`, non-default, not future; omitted on reruns preserves manifest date |
| `LoadTesting:SeedWaitTimeoutSeconds` | `120` | 1–600 per seed stage |
| `LoadTesting:TokenFilePath` | `~/.corebanking-load-tests/tokens.json` | Supply an **absolute** private path outside repo; shared by refresh, seed, launcher and workers |
| `LoadTesting:WorkerCount` | `1` | 1–4 |

Without `LoadTesting:SeedSet`, AppHost generates one fresh seed set when it builds
the topology and passes that fixed value to the automatic seed job. Restarting or
retrying the child seed job within that AppHost launch reuses the same set and
manifest, preserving safe partial recovery. A new AppHost launch generates a
different set, regardless of worker count; this handles a reset disposable DB
without deleting manifests or choosing a count-derived name. Worker-only restarts
do not refresh tokens or create another pool.

The generated default intentionally creates a new bounded pool (four accounts by
default) on each AppHost launch, including when a database persists. To reuse a
pool or recover an explicit seed set against the same live database, configure
`LoadTesting:SeedSet` with that exact name. For an explicit set whose database was
reset, retain its manifest and choose a different explicit name, for example:

```sh
dotnet run --project src/CoreBanking.AppHost -- --LoadTesting:Enabled=true --LoadTesting:SeedSet=local02
```

For manual recovery of an automatic launch, get the generated name from the
`manifest=.../seed-<tenant>-<set>.json` line in that launch's `loadtest-seed` log
and pass the same `--seed-set <set>` to the manual helper. Do not delete manifests,
purge business data, or choose new sets to hide an ambiguous write; see recovery
below. Each new set consumes bounded account references.
Each helper is a visible one-shot resource, not a worker startup hook or a hidden
background shell. A failed helper is not readiness: inspect its logs, fix the
cause, and restart the failed preparation/dependents only while all load is idle.

### Manual fallback and token expiry

No post-start commands are normally needed; the launcher checks expiry before
each run. If Keycloak restarts, its signing keys may change while existing
tokens still appear fresh. Rerun **`loadtest-tokens`** in Aspire after Keycloak
is healthy and no run or preflight is active. Only reseed if you actually need to
recover the seed for the **same live topology**. The manual fallbacks are:

```sh
dotnet run --file scripts/load-testing/refresh_tokens.cs -- demobank
SEED_SET='launch-<generated-id>' # replace with the exact set from the loadtest-seed log
dotnet run --file scripts/load-testing/seed.cs -- demobank --accounts 4 --seed-set "$SEED_SET"
```

Manual refresh still prompts for usernames and hidden passwords, ignoring secret
environment variables unless `--non-interactive` is explicitly supplied. That
mode requires **both** `LOADTEST_TELLER_PASSWORD` and
`LOADTEST_OPERATIONS_PASSWORD`; it never prompts or accepts password arguments.
For an AppHost-created pool, replace `<set-from-loadtest-seed-log>` with the
generated set in its manifest path; the standalone seed CLI's omitted `--seed-set`
still defaults to `default`. Use your configured tenant/count/set/date and add
`--token-file /absolute/private/path` to both helpers if customized. Seed output
is never a request to start load.
For automated fallback, supply environment secrets through a secure process launcher,
not shell arguments/history.
The C# refresher and seeder share private-file and JWT validation code in the
package-free `CoreBanking.DemoFixtures` project. Refresh requests disable redirects
and proxies, cap response bodies at 40 KB and enforce a ten-second deadline per
identity **including response-body receipt**. Failed acquisition or validation
does not replace the previous token pair. Manual passwords are read with terminal
echo disabled; redirected input is rejected rather than reading a visible password.

Workers reload the private token snapshot during setup and before each logical
operation, keeping it across retries/observers. **Never manually refresh tokens
or restart either preparation resource while a workload or preflight is active.**
Do not restart the entire AppHost just to refresh tokens: that may reset the DB.

### Seed fixture contract and recovery

- The standalone seed CLI defaults to four accounts, seed set `default`, and the
  current `America/New_York` calendar date. AppHost supplies a fresh launch-scoped
  set unless `LoadTesting:SeedSet` is explicitly configured. `--accounts` is bounded to 1–32;
  `--business-date yyyy-MM-dd` may select a non-default date no later than today.
  A rerun without that flag retains the manifest's original business date,
  even on another day. Retain the same account count and seed set on reruns.
  The helper has no remote URL, currency, password or bearer-token argument.
  HTTP redirects and proxy environment variables are not followed.
  The seed helper requires the .NET 10 SDK and x64 or arm64 Linux or macOS Unix file
  permissions and locks. Both preparation helpers are C# file scripts; only the
  optional post-run result summarizer remains Python.
- One synthetic Party is registered with the walkthrough's deterministic
  `DEMO-APPROVE-…` screening reference; no additional KYC call is needed.
  Teller handles Party/opening; existing **ops** handles Products and Finance.
  No new fixture role or token-file key is needed (`Teller` and `Operations`
  remain unchanged). Both JWTs are sanity-checked for tenant, issuer, audience,
  role and expiry before writes; policy-protected reads then check API
  authorization in all four contexts. Finance's existing read-only
  `/api/dev/tenants/{tenantId}/portal-history/preflight` must positively confirm
  `Development` and the selected tenant; an absent route is not permission to
  seed. Its historical close listing is not used as a load-readiness claim.
  JWT decoding does not verify signatures;
  the APIs remain authoritative. Refresh tokens after a Keycloak restart or
  expiry and resume the same command; never put tokens in the manifest.
- A dedicated synthetic Checking product has one version: effective on the
  selected business date, USD, rate `0.05`, no fees, `Actual365`, `ToEven`.
  Each account opens with synthetic `100.00`, version 1 and the same explicit
  date. The helper waits for Party's approved onboarding projection and the
  Products catalog, then retries **only the two known no-write Accounts
  eligibility 400 responses** while broker-fed facts arrive. Successful
  opening proves Accounts' local eligibility gates passed.
  Authoritative account terms/status, opening transaction and balance
  projections, Accounts directory/product labels, and the exact balanced
  Finance opening journal must all be visible before readiness is saved.
- Keep the ignored, nonsecret `artifacts/load-tests/seed-<tenant>-<set>.json`
  manifest. It records write-ahead intents and stable per-fixture retry keys.
  Concurrent invocations of the same seed set are rejected. Every rerun checks
  live Party/product/accounts, terms, tenant-local projections and journals;
  an old `ready` field alone is never trusted. Completed keyed commands are
  not reposted, so routine reruns do not consume additional account references
  (the application limit remains 9,999 per tenant).
- A lost Party/draft/opening response can be resumed with the **same**
  command/key. Terms definition has **no API idempotency support**: after an
  ambiguous outcome the helper only accepts an exact committed version from
  the Products aggregate. If absent, it stops rather than reposting.
  Publication is API-idempotent. Conflicts, denied reads, unexpected failures,
  rejected screening and projection timeouts are terminal, not success.
  Polling defaults to 120 seconds per stage (`--wait-timeout 1` through `600`);
  each HTTP exchange, including its body, has at most a five-second budget.
- After a database reset, missing recorded fixtures cause an explicit stale
  manifest error **before new writes**. Restore the owned topology or choose a
  new set, for example:

  ```sh
  dotnet run --file scripts/load-testing/seed.cs -- demobank --accounts 4 --seed-set local02
  ```

  Changed definitions, externally changed/retired/frozen fixtures or lost
  manifests also require investigation or an explicit fresh set, not deletion
  of data. No helper purges queues, resets a database, repairs eligibility or
  silently adopts foreign fixtures. Repeated new sets consume references.

Seeding is **outside measured load**. Its opening events, broker/projection
activity, cache warming and initial journals affect subsequent warm-up.
Wait for readiness before running DFrame, and treat any warm-up as a separate
bounded manual run. Reused pools accumulate transaction history; use matching
datasets/history when comparing runs, or explicitly select a fresh seed set.
Readiness is a point-in-time check, not a reservation against concurrent staff
activity. No scheduler or deposit traffic is started by the seed helper.

## Start a bounded workload

Open **Launch load test** in Aspire (or `http://localhost:7312/launch`).
Select either workload, set total requests, per-worker concurrency and worker
limit, then click **Start bounded run**. All launches use DFrame **Request**
mode. A start is only accepted when the requested workers are connected.

| Workload | Parameters | What constitutes completion |
| --- | --- | --- |
| `Deposit to Finance (closed full journey)` | Enter `amount` (0.01–1000.00, up to two decimals); the launcher validates the ready seed manifest and supplies tenant, ordered account IDs and business date. | HTTP 200 returns a transaction ID; the matching balanced Finance journal and exactly one matching Accounts transaction projection must both be visible. |
| `EOD audit job (closed persistence journey)` | Uses the startup tenant; amount is ignored. | HTTP 202 returns a job ID; the exact tenant/job record must then be readable from Finance. This measures **audit-job persistence only**, not daily accrual, settlement, or full EOD business processing. |

Before dispatch, the controller reuses the shared private pair if **both** tokens
pass local validation and have **more than two minutes** remaining. Otherwise
it makes one refresh of the pair, validates both tokens and atomically replaces
the file, then verifies what workers will read. A failed preflight displays
**Token preflight failed. No run started.** No new Keycloak requests are made
during measurement. The two-minute margin is not a guarantee for arbitrarily
long runs; keep runs within the remaining token lifetime. If a custom local realm
issues tokens too short to meet the margin, launch fails instead of starting
with a nearly expired pair.

Use **Observe in DFrame** after launch to inspect the live run and history.
Workers report successful requests to DFrame in batches of five per workload
instance, and flush any remainder at the end. Use Grafana's logical operation
stages or the worker ledgers to distinguish delayed display updates from a
stalled run.
DFrame 2.0.0 native **Execute/Repeat** still calls the engine directly and
bypasses the launcher and its preflight. There is no supported before-start hook
or observation-only UI switch in that package. Do not use the native controls
to start runs. Its optional REST API is disabled. Worker control stays on HTTP/2
port `7313`.

Set total requests to 1–10,000, concurrency to 1–32, and the worker limit to at
most the configured worker count. Duration, infinite, and repeat modes are not
available in the launcher. Keep initial runs small and use only
disposable local fixtures. Retries reuse the original idempotency key and request
semantics; do not treat an admission response alone as business completion.
Each HTTP attempt includes full body receipt in its five-second deadline, with
at most four total admission attempts by default. HTTP 409 and 5xx, request
deadlines, and transport failures retry with the **same Idempotency-Key and body**.
Backoff is 50/150/400 ms plus independent jitter of up to 25% per delay (bounded
to 500 ms for later retries). Set worker configuration
`LoadTesting:MaxAdmissionAttempts` (environment `LoadTesting__MaxAdmissionAttempts`)
to 1–8 to change the total attempt limit. Exhausted **409 Conflict is a clean
rejection**, not an uncertain admission: the ledger stage is `rejected` with
`detailCode=http_409_conflict`, and it does not block the next run. Exhausted
5xx remains uncertain (`missing`) and blocks further runs until reconciled;
a later non-conflict rejection does not erase earlier uncertainty. Admission
exceptions include the HTTP status and outcome; terminal HTTP ledger detail
codes also retain the status. Completion observation has a thirty-second deadline
and each observer GET is also bounded to five seconds including its body.
The deposit observer currently reads the account's full transaction projection;
its cost grows with account history, so use fresh, shallow-history synthetic
accounts for comparable runs.

Deposits default to `LoadTesting:AccountSelection=Partitioned`. Each worker
round-robins only account IDs whose **zero-based index in the supplied accountIds
list** modulo `LoadTesting:WorkerCount` equals `WorkerSlot - 1`. The launcher supplies the same
ordered seed pool to every worker. AppHost passes its validated worker count to every
worker. If the pool has fewer accounts than workers, an empty partition falls
back to the single account at `(WorkerSlot - 1) % accountCount`; sharing is then
unavoidable. Multiple concurrent requests within one worker can still contend.
For deliberate shared-stream contention, export
`LoadTesting__AccountSelection=Shared` before launching AppHost (or set
`LoadTesting:AccountSelection` on standalone workers); every worker then
round-robins the entire pool. Partitioning does not apply to EOD.

These are native DFrame **closed-loop** workloads: each request waits for its
business observer before another request occupies that execution slot. Their
latency and throughput are not fixed-arrival-rate capacity claims, and can hide
backlog under saturation. Strict paced/open-model scheduling and remote workers
are later phases.

## Results, dashboards, and interpretation

- Grafana: `http://localhost:13000`; Prometheus: `http://localhost:19090`.
  The Grafana dashboard is provisioned automatically. Missing series display as
  No data; they are not zero-valued success.
  Outstanding count/oldest-age gauges are intentionally **worker-wide**, with no
  tenant/workflow labels; their queries ignore those dashboard filters. Failure
  and cancellation counters retain tenant/workflow filters. Count gauges omit a
  UCUM unit so the collector exposes `loadtest_outstanding`, not the misleading
  `_ratio` suffix produced for a gauge with unit `1`.
- Worker ledgers are append-only JSONL under ignored
  `artifacts/load-tests/worker-slot-*.jsonl`, capped at 64 MiB per worker.
  Copy the execution ID from DFrame's result page and reconcile all worker files:

  ```sh
  python3 scripts/load-testing/summarize.py \
    --execution-id '<DFrame execution ID>' \
    --expected-operations 100 \
    artifacts/load-tests/worker-slot-*.jsonl
  ```

  The report separates submitted, accepted, journal-committed, projection-visible,
  audit-persisted, failed, cancelled, and unresolved operations. A nonzero exit
  means the ledger count differs from DFrame's configured `TotalRequestCount` or
  the run did not fully reconcile; compare the DFrame result page as well. Ledgers contain synthetic operation
  identifiers and idempotency keys, never bearer tokens; archive them securely
  if they are retained.
- `loadtest.http.attempts` labels 409 attempts with `outcome=conflict`;
  `loadtest.admission.retries` counts actual retries by workflow, tenant,
  worker slot, and cause outcome. The existing HTTP-attempt dashboard panel groups
  by outcome and displays conflicts automatically; retries are not extra logical
  operations.
- Dashboard business latency includes submission through the observed stage.
  Deposit `business_committed` is Finance journal visibility; `read_visible`
  additionally requires the Accounts transaction projection. EOD `audit_persisted`
  is only the exact persisted audit record. HTTP attempts, logical operations,
  queue backlog, durable inbox/outbox, and projection visibility are distinct
  measures. RabbitMQ ready means awaiting delivery; unacked means delivered but
  not acknowledged. Oldest ready-message age is not measured.
- The worker/controller, SUT, collector, observer, and broker all run beside one
  another by default. Compare repeatable, identical small Request-mode runs with
  one and then multiple workers; watch generator CPU/RSS, GC/thread-pool activity,
  client concurrency, observer latency/errors, collector health, SUT latency, and
  achieved throughput together. This diagnoses generator/observer pressure but
  does **not** isolate or prove causation. Keep code, dataset, worker count,
  request count, concurrency, and telemetry configuration fixed when comparing
  SUT runs. No calibrated overhead or capacity claim is shipped.
- Any cancellation, uncertain admission, observer timeout, unresolved operation,
  worker/controller disconnect, or incomplete ledger means the run is not a
  success. An unresolved operation remains outstanding in that worker process
  and prevents another run there; first retain and reconcile its ledger. Restarting
  a worker clears in-memory gauges but does not remove its ledger or resolve the
  banking operation.

## Disabled-mode behavior and boundaries

Without `--LoadTesting:Enabled=true`, AppHost creates no DFrame, collector,
Prometheus, or Grafana resources and does not add load-test metrics/exporters to
the banking APIs. Enabled mode adds an OTLP metrics-only collector in parallel
with Aspire's existing metrics/traces/logs; it does not route banking telemetry through
the metrics-only pipeline. Queue, Wolverine, and Marten metrics are observations,
not replacements for the per-operation ledger. Startup/metric regression checks
do not establish full banking-path or token-signature validity. Start performance
traffic only through the local launcher's explicit Request-mode submission; no calibrated
capacity or full-topology verification is implied.

## Review revision verification — 2026-11-16

The following focused commands passed (38 .NET cases and four Python cases):

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter FullyQualifiedName~LoadTestingTests --verbosity quiet
python3 -m unittest discover -s scripts/load-testing -p 'test_*.py' -v
dotnet build tests/CoreBanking.LoadTests.Controller/CoreBanking.LoadTests.Controller.csproj --no-restore --verbosity quiet
dotnet build tests/CoreBanking.LoadTests.Worker/CoreBanking.LoadTests.Worker.csproj --no-restore --verbosity quiet
dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --no-restore --verbosity quiet
```

An isolated process smoke used a real metrics collector at `localhost:14317` and
the actual environment variable
`OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:24317` (an intentionally unreachable
Aspire stand-in). Development ServiceDefaults probe processes returned HTTP 200
from `/alive` with load testing both disabled and enabled. The enabled controller
returned UI HTTP 200 on isolated port `27312`; a worker connected over HTTP/2
on `27313` with an absent token file and waited for commands. No workload was
submitted and no banking ledger was created. Collector Prometheus samples
included `loadtest_outstanding{...,worker_slot="1"} 0` and
`loadtest_outstanding_oldest_age_seconds{...,worker_slot="1"} 0`, without
tenant/workflow labels, matching the worker-wide dashboard selectors. The
disabled probe emitted no load-test collector samples.

All smoke processes/container were stopped and their listener ports checked
free. SIGTERM cleanup emitted DFrame cancellation messages and a
ConsoleAppFramework disposed-`CancellationTokenSource` exception; this verifies
startup/readiness, **not graceful DFrame shutdown**. No full banking topology,
live Keycloak token refresh/signature validation, DFrame banking execution, or
performance measurement was performed. Dependency assets still resolve
MessagePack **2.5.307** for banking APIs/AppHost/tests and **3.1.12** only in the
isolated DFrame executables. Builds succeeded with NU1507 source-mapping
warnings; repository test-build analyzer/assembly-resolution warnings remain.

## Earlier seed helper validation (superseded)

This records the earlier helper iteration. Current C# validation is in the next section.

```sh
python3 -m unittest discover -s scripts/load-testing -p 'test_*.py' -v
```

The seed tests use fake APIs shaped from the Party, Products, Accounts and
Finance source contracts, including asynchronous visibility and masked Party
document references. They exercise staged preparation, bounded inputs, replay,
ambiguous outcomes, non-idempotent terms reconciliation, stale/reset manifests,
authorization failures, projection timeouts and journal mismatches.
Validation passed **31 load-helper/token/summary cases**, plus the existing
**24 historical-demo helper cases**. CLI help and whitespace checks passed.
**Live seeding remains unverified**: topology ownership was not established
for this change, and no running banking topology was seeded or load started. These tests
are not evidence of live Keycloak signature validation, broker delivery or
measured banking performance. No .NET files were changed for that earlier iteration.

## Automatic startup preparation verification — 2026-11-17

Current preparation uses C# file scripts `refresh_tokens.cs` and `seed.cs`,
sharing private-file and JWT validation in `CoreBanking.DemoFixtures`. The
obsolete Python refresher and its tests were removed after native tests passed.
The following commands passed:

```sh
dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --no-restore --nologo -v quiet
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~LoadTesting' --nologo -v quiet
python3 -m unittest discover -s scripts/load-testing -p 'test_*.py'
dotnet run --file scripts/load-testing/seed.cs -- --help
dotnet run --file scripts/load-testing/refresh_tokens.cs -- --help
git diff --check
```

Results: **112 C# tests**, including seed regressions, worker behavior, bounded
startup options, command construction, shared token paths and synthetic fixture
credential parsing. Native refresh tests cover missing/blank noninteractive
secrets without prompting or writing, manual prompting contracts,
request/body deadlines, response limits, failure preserving the existing pair,
manual-mode compatibility, private atomic replacement, reloads, file modes,
symlinks and invalid/duplicate JWT claims. The remaining **two Python summary
tests** pass. AppHost builds against pinned Aspire
13.6.1, including its native health and successful-completion wait APIs.
Builds retain existing package-source/advisory and test-analyzer warnings.
An actual native CLI invocation with both secret environment variables removed
also exited **1**, named the missing teller variable without prompting, and did
not acquire tokens or create its nonexistent private directory.

**Full Aspire startup remains unverified.** No user's AppHost was started/stopped,
no actual machine secret files were inspected, and no live banking fixtures or
DFrame workload were submitted. Fake credential responses and synthetic test
fixtures do not establish live Keycloak authentication, broker delivery, or
full-topology readiness.

## Live-startup failure fixes — 2026-11-17

The preparation scripts explicitly set `#:property PublishAot=false`. These local
tools intentionally use reflection-based `System.Text.Json` serialization
(including the shared private token writer); they have no native-AOT deployment
requirement. .NET 10 file applications otherwise disable reflection serialization
by default, unlike the linked xUnit test assembly. This fixes both private token
writes and seed manifest serialization without suppressing an exception or an
AOT/trimming advisory.

Aspire 13.6 also infers Kestrel endpoints from the controller's `appsettings.json`.
That inferred a third `grpc` endpoint alongside the explicitly declared
`worker-control` endpoint. The inferred endpoint was proxied: `dcp` owned port
7313 while DFrame tried to bind it directly. The controller project now excludes
inferred Kestrel endpoints and launch profiles. Exactly two explicit, unproxied
HTTP listeners remain: HTTP/1 UI on 7312 and HTTP/2 worker control on 7313.
The worker receives the control address from the endpoint reference. Standalone
controller `appsettings.json` defaults are unchanged.

Validation:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~LoadTesting' --nologo -v minimal
dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --no-restore --nologo -v quiet
dotnet run --file scripts/load-testing/refresh_tokens.cs -- --help
dotnet run --file scripts/load-testing/seed.cs -- --help
git diff --check
```

Results: **117 focused .NET cases passed**, including five endpoint/file-runtime
cases; AppHost built with zero errors and both original CLI help commands
exited zero. No new warnings originate from the added regression sources.

The file-runtime regressions run actual `dotnet run --file` child processes,
copying each script with its own file-app directives and shared project
reference. Only the entry point is replaced with an isolated probe: fake
identity-provider responses exercise noninteractive refresh, atomic private
token replacement/readback and permissions; seed probes write, reload and
update a manifest containing typed JSON values. Generated files and synthetic
tokens are deleted after each test. No test points authentication at live
Keycloak.

The topology regression constructs the actual AppHost without starting it,
asserts exactly two unproxied endpoints and their real Kestrel environment
values, then remaps those listeners to free loopback ports. Actual controller
and worker executables are launched with Aspire-style URL/OTLP environment
variables. The test verifies UI HTTP 200, HTTP/2 negotiation, one registered
worker via `/api/connections`, and `/api/isrunning=false`. No token file,
banking workload or operation ledger is created. Only these test-owned child
processes are terminated.

The user's running AppHost and banking services were not restarted or seeded.
**An AppHost restart by the user is still required** to replace the old DCP
endpoint model and rerun preparation; retrying only the controller under the
old model leaves the proxy collision in place. Live authentication, real seed
completion and full dashboard readiness must then be checked. These isolated
checks do not establish banking-path performance or live signature validity.
Existing NU1507 package-source warnings and Aspire/SignalR dependency
advisories remain; no package versions were upgraded. The file-app runs no
longer restore the native-AOT compiler just to run these local tools.
