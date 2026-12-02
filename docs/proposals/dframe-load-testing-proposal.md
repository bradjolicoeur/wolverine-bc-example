# Proposal: DFrame load testing with Aspire, OpenTelemetry, and Grafana

> **Implementation status:** A first opt-in local version has been added in this
> worktree. It includes isolated DFrame controller/worker projects, two bounded
> closed-loop workflows, an append-only result ledger, metrics and provisioned
> dashboards. An isolated smoke verified controller UI/static assets, one
> connected worker over HTTP/2, no automatic execution, Collector health, and
> scraped controller/worker process CPU/RSS metrics. Prometheus/Grafana
> provisioning loaded and all 23 panel queries parsed. This does not satisfy
> every proposal validation gate: end-to-end banking workload correctness,
> SUT and RabbitMQ/Wolverine/Marten metric families, cancellation under DFrame,
> repeatability, and performance calibration remain unverified. See the
> [run guide](../validation/dframe-load-testing.md).

**Author:** Architect · **Requested by:** Brad Jolicoeur · **Researched:** 2026-11-16

**Status:** Proposal, not an implementation or an adopted performance SLO. No benchmark results are claimed.

## 1. Recommendation

Add an **opt-in, Development-only DFrame controller and separate worker processes** to the existing Aspire AppHost. Begin with:

1. **Deposit → Accounts event/outbox → RabbitMQ → Finance journal → Accounts/Finance read-model visibility.**
2. **Finance EOD admission → durable outbox → RabbitMQ → persisted EOD audit job.**

Both workflows already start with HTTP POST and have queued downstream work. No new business command or queue is needed. Measure admission, backend completion, and read visibility independently; a fast HTTP response or empty RabbitMQ queue is not proof that banking work finished.

Use custom .NET meters in the load harness, explicitly export Wolverine/Marten meters, and add a small local **OTLP Collector → Prometheus → Grafana** stack. Preserve Aspire’s trace/log experience and CritterWatch’s existing operational views. Build one purpose-specific Grafana dashboard, with harness health beside application/queue/projection health.

**Conditional DFrame fit:** good for C# scenarios, distributed workers, and concurrency-based testing; not a verified turnkey arrival-rate engine, Aspire integration, or OTEL dashboard product. Scoped package isolation has passed scratch restore/build checks; live hosting, cancellation accounting, and instrumentability still need validation. Defer a custom open-model scheduler until those gates pass.

**Selected dependency approach (2026-11-16):** keep the central MessagePack **2.5.307** pin for existing services and AppHost. Use MessagePack **3.1.12** only in the separate DFrame controller/worker projects, with a per-project `PackageVersion Update="MessagePack" Version="3.1.12"` and `PrivateAssets="all"` on their AppHost project references. Do not upgrade CritterWatch or the solution-wide MessagePack pin for this integration.

## 2. Evidence and current baseline

### Repository inspected

Source baseline: local HEAD `5e3158704e388d79564d75d4def92387eb3fccd2`. Relative links below refer to this worktree. Source is authoritative where older walkthroughs differ.

| Existing capability | Evidence and consequence |
|---|---|
| .NET 10; Aspire 13.6.1; Wolverine 6.56.0; Marten 9.57.0; OTEL packages 1.20.0 | [SDK](../../global.json), [central packages](../../Directory.Packages.props). DFrame is not currently referenced. |
| Local PostgreSQL, RabbitMQ management plugin, Keycloak, five banking contexts, Portal, CritterWatch | [AppHost](../../src/CoreBanking.AppHost/Program.cs). Separate tenant/master databases per context; `demobank` and `harborcu`. No shared business tables. |
| Existing OTLP logging/tracing/metrics infrastructure | [ServiceDefaults](../../src/CoreBanking.ServiceDefaults/Extensions.cs): ASP.NET Core, HttpClient, runtime metrics, application ActivitySource, OTLP exporter when endpoint is present. **No explicit Wolverine/Marten meter/source registration.** |
| Existing telemetry backend is Aspire dashboard, not Grafana | AppHost contains no Collector, Prometheus, or Grafana resources/provisioning. These are proposed additions, not a replacement for a stack already present. |
| Health waits are not business readiness | AppHost uses `/health` and dependency waits. ServiceDefaults’ self check cannot prove product eligibility, broker-fed model convergence, or an async daemon’s freshness. |
| Durable messaging and explicit error storage | Accounts/Finance use durable messaging. [Finance Program](../../src/CoreBanking.Finance.Service/Program.cs) disables Rabbit native DLQ and configures retry/error-queue policies. Track Wolverine error storage, not an assumed native DLX. |
| Async read models, currently single-node daemons | Accounts and Finance persistence call `AddAsyncDaemon(DaemonMode.Solo)`. Increasing worker count is fine; scaling application/daemon replicas needs a separate, version-specific coordination decision. |
| Safe disposable local fixtures | [Account walkthrough](../../scripts/demo/01-open-account.md), [history fixture](../../scripts/demo/portal_history.py), [reset guide](../../scripts/demo/reset.md). Reuse identity/eligibility patterns, not the whole October history scenario as an automatic load fixture. |

### DFrame upstream: verified facts versus gaps

Primary reference is release **2.0.0**, published **2026-02-26**, tag commit
`7b6c5449a55ed8910b7b4dde63c3d6519bff5d34`:

- [Release notes](https://github.com/Cysharp/DFrame/releases/tag/2.0.0)
- [Pinned README](https://github.com/Cysharp/DFrame/blob/7b6c5449a55ed8910b7b4dde63c3d6519bff5d34/README.md)
- [Worker execution engine](https://github.com/Cysharp/DFrame/blob/7b6c5449a55ed8910b7b4dde63c3d6519bff5d34/src/DFrame.Worker/DFrameWorkerApp.cs)
- [Result aggregation](https://github.com/Cysharp/DFrame/blob/7b6c5449a55ed8910b7b4dde63c3d6519bff5d34/src/DFrame.Controller/Controller/SummarizedExecutionResult.cs)
- [Controller hosting](https://github.com/Cysharp/DFrame/blob/7b6c5449a55ed8910b7b4dde63c3d6519bff5d34/src/DFrame.Controller/RunDFrameController.cs)
- [REST routes/request bodies](https://github.com/Cysharp/DFrame/blob/7b6c5449a55ed8910b7b4dde63c3d6519bff5d34/src/DFrame.Controller/RestApi.cs)
- [Upstream dependencies](https://github.com/Cysharp/DFrame/blob/7b6c5449a55ed8910b7b4dde63c3d6519bff5d34/src/Directory.Packages.props)

| Topic | Verified finding | Design implication / unverified part |
|---|---|---|
| Topology | One controller (Blazor Server UI), multiple worker processes. Workers connect to the controller using MagicOnion/gRPC. | “Master” means controller here. Test HTTP traffic goes directly from workers to the SUT, **not through the controller**. |
| APIs | `Workload.ExecuteAsync(WorkloadContext)`; `SetupAsync`, `TeardownAsync`, `Complete`; constructor DI/parameters. `DFrameApp.CreateBuilder`, `RunControllerAsync`, `RunWorkerAsync`; standalone `WebApplicationBuilder.RunDFrameControllerAsync` and `IHostBuilder.RunDFrameWorkerAsync`. | Custom typed banking scenarios and metrics can use these extension points. Lifecycle adaptation to this repo’s ServiceDefaults still needs a spike. |
| Ports | README’s `DFrameApp.Run(7312, 7313)` means **HTTP/1 UI/REST 7312**, **HTTP/2 worker-control listener 7313**. Ports are configurable, not protocol-mandated. | Worker-control port is not an HTTP load endpoint. Workers need no inbound data port for normal execution. |
| Load models | Request = fixed execution count; Duration = time-bounded loop; Infinite = loop until stopped; Repeat = successive completed request rounds increasing load/worker selection. Concurrency is per worker; four workers × ten = forty active workload instances. | Sequential awaited executions per instance are a **closed model**. Repeat is not a guaranteed smooth timed ramp. No native independent constant-arrival-rate, Poisson, or scheduled-arrival/coordinated-omission correction API was verified. |
| Worker scale | `Workerlimit`, `Concurrency`, `VirtualProcess` and controller address options exist. | `VirtualProcess` creates additional connections within the **same OS process**, not CPU/memory isolation. Prefer real workers. Distribute global targets explicitly; do not accidentally multiply a global rate by worker count. |
| Timing/results | Engine times the complete awaited `ExecuteAsync`; result summaries have counts, errors, min/max/average, median, p90/p95. Percentiles use a bounded per-worker elapsed buffer (default 100,000), not an all-run global distribution. | Add OTEL histograms for aggregatable distributions. A returned HTTP 500 is not a DFrame failure unless the workload checks it/throws. Successful DFrame execution is not business completion unless the scenario makes it so. |
| Reporting overhead | Progress batching (`MinBatchRate`, `MaxBatchRate`, default 500/1,000) trades freshness for overhead; README warns reporting can reduce achieved RPS. | Measure/control reporting settings and batch flush time. These options govern **progress reports**, not request rate. |
| Persistence/automation | History is in memory by default; `IExecutionResultHistoryProvider` allows custom persistence. REST start/cancel/status/results and `DFrame.RestSdk.DFrameClient` are documented. | JSON manifests, reconciled business results, durable run history, OTEL export, dashboards, and CI gates are custom work. No built-in Aspire/OTEL integration was established in the inspected sources. |
| Runtime | Release notes say “Adopt .NET 10” and README asks controller hosts for `Microsoft.NET.Sdk.Web` plus `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>`. Controller/Worker library project targets at the tag are `net8.0`. Published packages require MessagePack >= 3.1.4. | Consuming net8 libraries from net10 hosts is normal; scratch net10 controller/worker and Aspire parent projects restored and built with the selected isolation. Without it, the central **2.5.307** pin reproduces **NU1109**. Live RPC/hosting remains untested. |
| Maintenance | Repository is not archived; latest inspected master is `21a2849549c19f28951d19a77cd572d6f0177c60`, dated 2026-10-07; 14 commits ahead of 2.0.0. MIT license. | Recent activity is not a support SLA or evidence of sustained performance-test maintenance. Pin the published release, not moving master; audit release/package/source consistency. |

**Important source discrepancy:** 2.0.0 release notes describe moving batch flushing to a `finally` block. The inspected tagged worker code still shows residual flush after the loop and cancellation handling inside execution’s `finally`. A matching cancellation can break while recording a result without an error string. Do not assume every cancellation is reliably reported as failed or every partial batch survives every fault. Own submitted/terminal/censored accounting, and test cancellation/report disconnect explicitly before relying on DFrame summaries.

Example **upstream REST command**, not yet executable against this repository:

```bash
curl -X POST http://localhost:7312/api/request \
  -H 'Content-Type: application/json' \
  -d '{"Workload":"DepositToFinance","Concurrency":4,"Workerlimit":1,"TotalRequest":100}'
curl http://localhost:7312/api/isrunning
curl http://localhost:7312/api/latestresult
curl -X POST http://localhost:7312/api/cancel
```

`DepositToFinance` is a proposed workload name. `controller`/`worker` CLI switches shown in upstream README are application-authored dispatch logic, not a globally installed DFrame CLI.

### MessagePack investigation and selected resolution

Published [DFrame.Controller 2.0.0 metadata](https://api.nuget.org/v3-flatcontainer/dframe.controller/2.0.0/dframe.controller.nuspec) and [DFrame.Worker 2.0.0 metadata](https://api.nuget.org/v3-flatcontainer/dframe.worker/2.0.0/dframe.worker.nuspec) require MessagePack >= 3.1.4. The repository's central transitive pin produces NU1109 in a matching scratch project graph. That pin was introduced for existing transitive dependency security fixes, not application-authored serializer code.

A scratch Aspire 13.6.1 parent with net10 DFrame hosts restored and built successfully with per-host MessagePack **3.1.12** overrides and `PrivateAssets="all"` on the DFrame resource project references. Resolved assets retained **2.5.307** in AppHost and **3.1.12** in both DFrame processes. Version 3.1.4 emitted NU1902/NU1903 audit warnings in the trial; 3.1.12 did not emit MessagePack audit warnings. This proves restore/compile isolation, not live serialization or Aspire resource discovery.

As checked on 2026-11-16, published [CritterWatch 1.3.0 metadata](https://api.nuget.org/v3-flatcontainer/critterwatch/1.3.0/critterwatch.nuspec) and [Wolverine.CritterWatch 1.3.0 metadata](https://api.nuget.org/v3-flatcontainer/wolverine.critterwatch/1.3.0/wolverine.critterwatch.nuspec) still specify MessagePack 2.5.307; upgrading them alone would not resolve the central-pin conflict. Apply the selected isolation when implementing the hosts, including any future project using DFrame.RestSdk, rather than changing existing service dependency graphs.

## 3. The two concrete workflows

### A. Deposit to Finance and visible balances — primary scenario

**Ingress:** `POST /api/accounts/{accountId}/deposits`, Accounts HTTP port 18081.
Body: `{ "amount": 1.00, "currency": "USD", "businessDate": "2026-11-16" }` for an appropriately dated USD fixture.
Requires a Teller token and exactly one valid `Idempotency-Key`. Response is **200** with `transactionId`.

**Existing execution path:**

1. [PostDeposit](../../src/CoreBanking.Accounts.Service/Features/Transactions/PostDepositEndpoint.cs) calls
   [AccountTransactionCommand.Execute](../../src/CoreBanking.Accounts.Service/Features/Transactions/AccountTransactionCommand.cs).
   Accounts validates preconditions/idempotency, uses `FetchForWriting<DepositAccount>`, appends `AccountDepositPosted`, inserts the idempotency receipt, and publishes
   [AccountTransactionPostedV1](../../src/CoreBanking.Accounts.Contracts/V1/AccountTransactionPostedV1.cs).
2. [Accounts routing](../../src/CoreBanking.Accounts.Service/Program.cs) sends that contract with durable outbox to topic exchange **`accounts.events.v2`**, routing key **`account-transactions`**, bound to queue **`finance.account-transactions`** through `ToRabbitRoutingKey(...)`.
3. [Finance listener](../../src/CoreBanking.Finance.Service/Program.cs) uses its tenant/provenance mapper and durable inbox.
   [AccountTransactionPostedHandler](../../src/CoreBanking.Finance.Service/Features/GeneralLedger/AccountTransactionPostedHandler.cs) validates the authenticated publisher/tenant, deduplicates by `SourceEventId`, and creates a balanced journal through [GLJournalPosting](../../src/CoreBanking.Finance.Service/Features/GeneralLedger/GLJournalPosting.cs).
   For deposits, lines are `synthetic-cash +amount`, `deposit-liability -amount`. `TransactionId == SourceEventId` is enforced.
4. [AccountBalanceProjection](../../src/CoreBanking.Accounts.Service/Persistence/AccountBalanceProjection.cs) asynchronously exposes the transaction in Accounts.
   [TrialBalanceProjection](../../src/CoreBanking.Finance.Service/Persistence/TrialBalanceProjection.cs) asynchronously updates the tenant Finance balance.
   Registration is in [Accounts persistence](../../src/CoreBanking.Accounts.Service/Persistence/MartenConfiguration.cs) and [Finance persistence](../../src/CoreBanking.Finance.Service/Persistence/MartenConfiguration.cs).

**Synchronous versus queued:** the Accounts HTTP write executes synchronously in the request transaction; the queued backend portion is the Finance posting, not the original deposit endpoint itself. Do not describe the 200 response as “queued deposit fully completed.”

**Completion contract:**

- `accepted`: valid HTTP 200/receipt recovered using the same key. Track HTTP attempts separately from unique logical deposits.
- `business_committed`: exactly one balanced Finance journal matching the returned transaction/source ID and fixture facts.
- `read_visible`: Accounts transactions include that ID and Finance projection has applied that journal’s event sequence.
- `reconciled`: final balances equal seeded balances plus unique deposits, without missing/extra/duplicate journals or cross-tenant contamination.

Existing observation endpoints:

- Accounts `GET /api/accounts/{accountId}/transactions` ([source](../../src/CoreBanking.Accounts.Service/Features/Transactions/GetAccountTransactionsEndpoint.cs)).
- Finance Development diagnostic `GET /diagnostics/tenants/{tenantId}/journals/{id:guid}` ([source](../../src/CoreBanking.Finance.Service/Features/GeneralLedger/GetJournalDiagnosticsEndpoint.cs)), using `transactionId` as journal ID, Operations token.
- Finance `GET /api/finance/trial-balance` ([source](../../src/CoreBanking.Finance.Service/Features/GeneralLedger/GetTrialBalanceEndpoint.cs)), FinanceRead token; returns projection/event target positions, `isCurrent`, progress age, and balances.

The journal diagnostic does **not** expose its event sequence, and tenant-wide `isCurrent` can chase a moving target during continuous writes. The trial-balance endpoint also queries journal history and takes an evidence fence: polling it per request could dominate the benchmark.

**Proposed minimal observation addition, not implemented:** a Development-only, tenant-authorized **batched completion-status endpoint owned by Finance**, accepting at most 100 fixture transaction IDs, returning journal existence/validation, journal event sequence, and projection position captured consistently. Add the equivalent bounded Accounts visibility probe only if existing account-level reads prove too costly. Never give generators direct business-database credentials or treat a sampled `isCurrent` as per-request visibility. Use existing endpoints for an initial low-rate spike/final reconciliation; add the cheap bounded probe before claiming high-rate per-operation read-visible latency. The existing diagnostic’s path tenant is not itself derived from the user in its handler; new probes must enforce token/path tenant equality.

### B. Finance EOD admission and audit-job persistence — queued comparison

**Ingress:** `POST /api/ops/eod`, Finance port 18082, body
`{ "tenantId": "demobank", "correlationId": "<stable-per-logical-operation-guid>" }`,
Operations token plus `Idempotency-Key`; **202** with `jobId`, tenant, accepted.

**Path:**

1. [TriggerEndOfDayEndpoint](../../src/CoreBanking.Finance.Service/Features/EndOfDay/TriggerEndOfDayEndpoint.cs) validates tenant, acquires the Finance service identity and calls
   [ProcessAdmission.ExecuteAsync](../../src/CoreBanking.Processes/ProcessAdmission.cs).
2. Admission stores `ProcessAdmissionReceipt` and queues
   [EndOfDayRunRequested](../../src/CoreBanking.Finance.Contracts/EndOfDayRunRequested.cs) in a Marten outbox transaction.
   [Finance routing](../../src/CoreBanking.Finance.Service/Program.cs) targets **`finance.eod`**, durable outbox/inbox, Finance service identity mapper.
3. [EndOfDayRunHandler](../../src/CoreBanking.Finance.Service/Features/EndOfDay/EndOfDayRunHandler.cs) validates provenance, ignores an existing job stream, and appends **`EndOfDayRunStarted`** to
   [EndOfDayRun](../../src/CoreBanking.Finance.Service/Features/EndOfDay/FinanceEndOfDay.cs).
4. [GET `/api/ops/eod/{jobId:guid}`](../../src/CoreBanking.Finance.Service/Features/EndOfDay/GetEndOfDayRunEndpoint.cs) live-aggregates that stream. A matching 200 establishes backend audit-job persistence.

**Do not overclaim:** this is a lightweight **EOD audit/admission workflow**, not account-wide interest accrual, period close, or statement issuance. The model has no “all EOD banking work completed” status. There is no async EOD read-model projection to wait for; its GET is a live stream read. Full daily-accrual fan-out is a later scenario requiring its own explicit completion contract, not silently added here.

**Idempotency correction:** older [reset documentation](../../scripts/demo/reset.md) describes EOD as creating a new job every POST. Current admission source requires a key and returns the prior 202 receipt for identical tenant/actor/issuer/operation/key/semantic facts. Keep correlationId/body unchanged on retry; changed semantics return 409. Different keys intentionally create different audit jobs.

Use a bounded polling observer to measure POST start → matching GET 200. A timed-out POST with an uncertain commit must be recovered with the original key before counting it rejected. The existing Development fault switch can test one-shot retry recovery at low rate; do not assume it delays every job sufficiently to manufacture sustained backlog.

## 4. Fixtures, correctness, and safe execution

- Guard both AppHost feature flag and run coordinator: **`LoadTesting:Enabled=false` by default**, Development only, explicit owned local instance/allowed target addresses. Fail closed for nonlocal/public targets, unknown tenants, excessive duration/rate/concurrency, or missing authorization. Isolated generators may target an explicitly allowlisted private lab SUT; this is not permission to load production.
- Use existing `demobank` and `harborcu` allowlists/issuers from [BankTenantRegistry](../../src/CoreBanking.ServiceDefaults/BankTenantRegistry.cs); never select a tenant database from unchecked input. Verify `aud=core-banking-api`, issuer, roles and tenant claims using [BankAuthentication](../../src/CoreBanking.ServiceDefaults/BankAuthentication.cs).
- Seed a synthetic eligible Party, published effective Product/currency/version, then open a **bounded pool** of accounts via public APIs. Follow the account walkthrough’s exact eligibility polling gates, including Accounts’ local broker-fed models. Party/Product setup and initial Finance journals must settle before measurement.
- Do not create an account per iteration: display references are capped at **9,999 per tenant** in [OpenTenantAccount](../../src/CoreBanking.Accounts.Service/Features/Accounts/OpenTenantAccountEndpoint.cs). Initial uniform account-pool distribution distinguishes general throughput from contention. A separate named “hot-account” profile deliberately measures optimistic-concurrency pressure. Account histories/read models grow, so pin starting stream lengths and operation counts.
- Use existing local human fixture authentication for Teller and Operations/FinanceRead. The first implementation prompts for credentials outside measurement and atomically saves tokens to a user-only file outside the repository; workers reload snapshots without restarting disposable Keycloak (see the [run guide](../validation/dframe-load-testing.md)). Local issuer/tenant/expiry decoding is only a sanity check; API authentication remains authoritative. EOD’s server-side Finance service token acquisition **is** part of admission cost. Never print tokens, read `.env`, put secrets in manifests, or bypass provenance by injecting broker messages.
- Prefer cached, bounded `SocketsHttpHandler` clients and explicit timeouts; no new HttpClient per iteration. Existing ServiceDefaults applies a standard resilience handler to default clients: isolate load clients from automatic retry/rate-limiting policies. One deliberate idempotent recovery policy must be visible in attempts/retries; otherwise offered load and 5xx rates are misleading.
- Per logical operation, allocate a stable key such as `load-v1:<worker-slot>:<operation-number>:<nonce>` within the 128-character printable limit. Store key → returned transaction/job ID in a bounded on-disk ledger under `artifacts/load-tests/<run>/` (proposed). Run/transaction IDs belong in that ledger and sampled traces, not metric labels.
- HTTP `traceparent` follows W3C tracing. Preserve existing business correlation/provenance conventions; do not equate a business GUID with a trace ID. Verify propagation through the custom Rabbit mappers. No account IDs, tokens, or arbitrary baggage in metrics.
- Warm-up has its own manifest/time window and is excluded from measurement. Use fresh comparable fixtures for repeated baselines; fresh keys alone do not reset accumulated stream length, projection size, or GL history.
- Disable PortalHistory and DemoFaults for baseline runs. Keep Portal/CritterWatch activity policy constant and recorded (no active browsing/rebuilds/replay during measurement).
- Reset only the operator-owned disposable Aspire instance using the established reset guide, after preserving results. No broad container/volume deletion, queue purge, or deletion from a shared SUT. Never start/stop someone else’s AppHost. Use logical reruns for exploration, fresh owned topology for comparable baselines.

## 5. Aspire resource topology and lifecycle

Everything below is **proposed composition**, not DFrame-shipped integration.

```mermaid
flowchart LR
  R[Run coordinator and fixture seed] --> C[DFrame controller\nHTTP UI REST 7312]
  W1[DFrame worker 1] <-->|gRPC HTTP2 7313| C
  W2[DFrame worker N] <-->|gRPC HTTP2 7313| C
  W1 -->|POST and bounded completion GET| A[Accounts API]
  W2 -->|POST and bounded completion GET| F[Finance service]
  A --> AD[(Accounts tenant DB\noutbox and events)]
  AD --> Q[RabbitMQ\nfinance.account-transactions\nfinance.eod]
  F --> FD[(Finance tenant DB\noutbox inbox journals jobs)]
  Q --> F
  FD --> P[Async TrialBalance projection]
  A -. OTLP .-> O[OTEL Collector\n4317 gRPC / 4318 HTTP]
  F -. OTLP .-> O
  W1 -. OTLP .-> O
  W2 -. OTLP .-> O
  C -. OTLP .-> O
  O -->|Prometheus exporter 9464 metrics| M[Prometheus 9090]
  Q -->|Prometheus plugin 15692| M
  M --> G[Grafana 3000]
  O -. logs and traces .-> D[Aspire dashboard]
```

The EOD HTTP admission itself also publishes through the Finance outbox into `finance.eod`. The diagram’s database/queue arrows are logical delivery stages, not generators opening databases.

| Resource | Proposed wiring/readiness |
|---|---|
| `otel-collector`, `prometheus`, `grafana` | Ordinary pinned containers with read-only config mounts. Internal OTLP 4317/4318, exporter 9464, Collector health 13133; Prometheus 9090, Grafana 3000. Configure Collector self-telemetry as a distinct scrape target (port/schema pinned in the spike, not the application exporter). Bind exposed UIs to loopback, choose conflict-free host ports. Health/readiness plus scrape-target checks; startup alone is insufficient. |
| `dframe-controller` | `AddProject` of a Web SDK host; expose named `http` target 7312 and `worker-control` target 7313. Configure Kestrel **Http1** and **Http2** respectively, without a protocol-breaking HTTP/1 proxy on 7313. No Rabbit/DB credentials. |
| `dframe-worker-1..N` | Separate host processes referencing controller worker-control endpoint, Accounts/Finance and Keycloak endpoints, Collector export endpoint. Use real process slots; fixed bounded `worker_slot` resource label. Worker outbound API traffic is independent of control connection. |
| `load-test-runner` | Explicitly invoked run resource/script, not automatically firing when AppHost starts. References APIs/Keycloak/controller; waits for services, requested worker registrations, fixture convergence and telemetry availability. Seeds fixtures, starts upstream REST run, observes, drains, reconciles and saves artifacts. |

Implementation sketch: use existing `AddProject`, `WithReference`, `WaitFor`, and endpoint reference patterns; use explicit endpoint configuration for non-HTTP resources. `WithReference` alone does not configure DFrame’s `ControllerAddress`. Pass the named worker-control endpoint into that option using the host’s configuration adapter.

**Readiness caveat:** upstream controller hosting builds/runs the app internally and exposes no verified `MapHealthChecks` customization callback. Initial readiness can use `GET /api/connections` plus a control-port handshake; compare connections with configured process slots (`VirtualProcess=1`). A zero connection count means the controller is reachable, not that workers are ready. Add a wrapper/hosting adaptation only if needed in the spike; do not assume a native DFrame `/health`.

**Lifecycle:** run lock permits one measured run per SUT. Wait for fixture and zero-baseline pending work, warm up, measure, stop new submissions, then **drain with a separate token/budget**. DFrame cancellation/Duration stopping must not immediately destroy the business observer. Persist the ledger and flush OTEL before stopping workers; keep broker/application/collector alive through reconciliation. Controller or worker disconnect, restart, or incomplete flush makes the run suspect/invalid, not automatically successful.

**Scale-out:** first 1 → 2 → 4 local worker processes without changing SUT settings. Controller remains single. Later place workers/controller/observer on a separate lab machine, provision fixed private endpoints and compatible HTTP/2 reachability, and account for Keycloak’s configured `localhost:18080` issuer: preserve a routable issuer strategy consistently or update the entire lab allowlist configuration. Do not simply replace a token issuer string or disable JWT validation. Separate generator traffic from SUT/broker/DB resources with recorded CPU/memory budgets and network path. Aspire local orchestration is the first milestone; remote generator lifecycle/connectivity is a later explicit extension.

## 6. Telemetry pipeline and identity

Official references: [Aspire telemetry](https://aspire.dev/fundamentals/telemetry/),
[Wolverine instrumentation](https://wolverinefx.net/guide/logging.html),
[Marten OTEL](https://martendb.io/otel.html),
[Collector configuration](https://opentelemetry.io/docs/collector/configuration/),
[Collector Prometheus exporter](https://github.com/open-telemetry/opentelemetry-collector-contrib/blob/main/exporter/prometheusexporter/README.md),
[Grafana provisioning](https://grafana.com/docs/grafana/latest/administration/provisioning/).

1. Extend ServiceDefaults for relevant SUT hosts with `AddMeter("Wolverine*")`, `AddMeter("Marten")`, `AddSource("Wolverine")`, `AddSource("Marten")`. **Wolverine meters are service-qualified**, e.g. `Wolverine:CoreBanking.Finance.Service`; its trace ActivitySource is bare `Wolverine`. Registering only `AddMeter("Wolverine")` can silently omit all messaging metrics.
2. Register proposed `CoreBanking.LoadTests` and `CoreBanking.LoadObservation` meters/sources in harness/observer hosts. Add process/runtime/HTTP metrics and explicit histogram views. Marten event counters require `options.OpenTelemetry.TrackEventCounters()`; confirm daemon metrics against pinned Marten/JasperFx versions. Do not assume an unregistered meter exports itself.
3. Preserve Aspire-injected `OTEL_SERVICE_NAME` and `service.instance.id`; add stable resource attributes `service.namespace=corebanking`, `component_role=sut|generator|controller|observer|telemetry`, and bounded worker slot. Only the Collector’s **allowlisted** resource attributes become metric labels. Do not promote all attributes/baggage automatically.
4. Opt-in load mode redirects relevant hosts’ OTLP endpoint/protocol to Collector. Capture Aspire’s original dashboard endpoint and required auth header **before** overriding it, and configure a separate logs/traces export back to Aspire. Preserve those header values as secrets, not generated committed YAML. Avoid a Collector → itself loop and duplicate metrics exports. If fan-out adaptation fails, keep Aspire traces via a deliberately configured second SDK trace exporter and send metrics only to Collector; test this explicitly rather than claiming automatic fan-out.
5. Collector pipelines: OTLP receiver; memory limiter/batch processors; metrics → Prometheus exporter; logs/traces → Aspire. No Tempo/Loki deployment required for this scope. Use sampled traces and optional histogram exemplars; Grafana trace drill-down may link to Aspire rather than pretending Prometheus stores traces.
6. Use Collector exporter `translation_strategy: UnderscoreEscapingWithSuffixes`, no namespace, OpenMetrics enabled if exemplar compatibility passes. This maps dot/hyphen names to underscores and appends units/counter suffixes. Resource-label configuration has changed upstream (current docs prefer `resource_constant_labels`); choose/pin a compatible Collector release and validate its exact schema. Do not paste current-main configuration into an older image unquestioned.
7. Prometheus scrapes Collector `/metrics` at internal 9464, its own/Collector health telemetry, and RabbitMQ plugin 15692. Start with 5-second export/scrape intervals and 15-second dashboard refresh, record all intervals. Pin/observe Collector self-metric names for queue pressure/refused/dropped telemetry. Control sampling/batching consistently across comparisons.
8. Provision a stable Prometheus datasource UID, dashboard provider YAML and dashboard JSON under proposed `infra/load-testing/grafana/`. Mount provisioning into `/etc/grafana/provisioning`, dashboards into a separate read-only directory. Grafana datasource URL uses the **container-network Prometheus endpoint**, not `localhost:9090`. Keep config versioned and generated run artifacts out of source control.

### Proposed metrics contract

Names below are **custom OTEL instrument names**, not existing DFrame metrics. Counters are monotonic across process lifetime. Dashboards select the run’s time range and compute deltas; do not reset SDK counters between runs.

Allowed dimensions: `workflow=deposit|eod`, `tenant=demobank|harborcu`, `profile=closed|paced`, finite `stage`, `outcome=success|rejected|timeout|transport_error|cancelled|missing`, bounded `component_role`/worker slot. Queue/service/projection names come from a fixed allowlist. Never tag run ID, idempotency key, transaction/job/account ID, token subject, URL path with IDs, or exception text.

| Instrument | Type / unit | Definition |
|---|---|---|
| `loadtest.operations` | Counter / `1`, `stage=scheduled|submitted|accepted|business_committed|read_visible` | Unique logical operations at each stage; ledger, not HTTP attempts, establishes uniqueness. Each terminal stage is emitted once. |
| `loadtest.http.attempts` | Counter / `1`, finite outcome | Actual POST attempts including key-preserving recovery; GET observer calls use their own metric. |
| `loadtest.operation.failures` | Counter / `1`, finite reason/stage | Explicit terminal rejection/error/missing status. Do not infer all failures from exceptions. |
| `loadtest.http.duration` | Histogram / `s`, outcome | Actual HTTP start → response/error; separate failure/timeout population. |
| `loadtest.business.duration` | Histogram / `s`, `stage=business_committed|read_visible` | Worker monotonic submission start → observed exact-ID commit/visibility. If different observer process, use an owner-worker callback/paired acknowledgment so the owner computes duration; never subtract independent Stopwatches. |
| `loadtest.deadline.exceeded`, `loadtest.cancelled`, `loadtest.duplicates` | Counter / `1` | Timeouts/cancellations counted even if work later completes; duplicates count duplicate business effects, not benign duplicate HTTP receipts. |
| `loadtest.target.rate` | ObservableGauge / `1/s` | Configured global offered-rate target, emitted by runner only. For native closed runs use a declared comparison target if any, otherwise unavailable, not fabricated. |
| `loadtest.client.active`, `loadtest.client.pending`, `loadtest.outstanding` | ObservableGauge / `1` | Inflight POSTs, bounded local scheduler queue, accepted-not-visible logical work. |
| `loadtest.schedule.delay` | Histogram / `s` | Proposed paced profile’s actual-start minus intended-start using monotonic time; records generator failure to maintain target. |
| `loadtest.schedule.dropped` | Counter / `1` | Planned arrivals not submitted because generator capacity/limits were exhausted. Not SUT rejects. |
| `loadtest.observer.requests`, `loadtest.observer.errors` | Counter / `1` | Bounded observation traffic/failures. |
| `loadtest.observer.duration` | Histogram / `s` | Time in each batch/status query, including journal/read-view verification. |
| `loadtest.observer.pending`, `loadtest.observer.last.success.age` | Gauge / `1`, gauge / `s` | Observer outstanding checks and staleness; prevents blind “all green” dashboards. |
| `loadtest.outstanding.oldest.age` | Gauge / `s` | Oldest unresolved operation known to the harness. **Not RabbitMQ oldest-ready age.** |
| `banking.queue.wait` | Histogram / `s` | Proposed measured ingress-to-first-handler-start decomposition; label origin precisely. Envelope `SentAt` includes relay stages and wall-clock assumptions; not pure broker residence. |
| `banking.pending.oldest.age` | Gauge / `s`, `stage=outbox|inbox|error` | Low-frequency, bounded service-owned query of persisted pending/error timestamps; exact version/schema and timestamps require verification. |
| `banking.projection.pending.events` | Gauge / `1`, projection/tenant | Fixed target journal watermark minus applied projection sequence, clamped at zero. Sequence gap may include nonjournal events; label it a position gap unless filtered event count is computed. |
| `banking.projection.progress.age` | Gauge / `s` | Time since reported projection progress update, **not** event visibility latency. Idle-but-current projections may legitimately have old progress. |
| `loadtest.process.cpu.time`, `loadtest.process.memory` | Counter / `s`, gauge / `By` | Fallback custom CPU time/RSS when chosen .NET instrumentation does not expose them; sample outside hot loop. |
| `loadtest.network.bytes`, `loadtest.sockets.active` | Counter / `By`, gauge / `1` | Generator host/process-attributable byte totals and established sockets where platform instrumentation supports attribution; otherwise mark host-level/unknown. |

Use existing runtime meters for GC allocated bytes/heap/pause, thread-pool queue/workers/completions, lock contention; pinned-version exported names must be captured. HTTP active requests, connections, client request queue time and observer concurrency complement process metrics. Controller progress-report handling duration/bytes/backlog can be custom instrumentation if accessible; otherwise profile control traffic/process pressure without claiming a native DFrame report metric.

Infrastructure sampling is separate from workload clients: use low-frequency process/host counters and, if necessary, a narrowly privileged PostgreSQL monitoring connection owned by the observability resource. Database queries for lock waits/connections must not run per business operation. Docker/Podman/container VM attribution differs on macOS; label VM-wide CPU/network as such rather than attributing it to an individual generator. Avoid mounting an unrestricted container-runtime socket into the harness merely to obtain charts.

Histogram buckets in **seconds**: HTTP/scheduling `{.001,.005,.01,.025,.05,.1,.25,.5,1,2,5,10,30,60}`; business/visibility `{.01,.05,.1,.25,.5,1,2,5,10,30,60,120,300}` plus implicit `+Inf`. Add tighter boundaries around chosen gates. Report sample counts and overflow share; low-volume p99 is not persuasive. Wolverine execution/effective instruments are documented in **milliseconds**; do not silently graph them as seconds. Convert verified exports using recording rules.

## 7. Queue backlog, durable work, and completion are different signals

[RabbitMQ Prometheus guide](https://www.rabbitmq.com/docs/prometheus) verifies `rabbitmq_prometheus`, port 15692, aggregated `/metrics`, and per-object/detailed endpoints. Existing management-plugin enablement does **not** imply the Prometheus plugin is enabled.

- Enable the plugin in this local topology; pin/record the actual broker image/version. Scrape default node metrics plus selected detailed families (`queue_coarse_metrics`, `queue_consumer_count`, `queue_delivery_metrics`, `queue_exchange_metrics`) for the two workload queues/vhost.
- Official current detailed series include `rabbitmq_detailed_queue_messages_ready`, `rabbitmq_detailed_queue_messages_unacked`, `rabbitmq_detailed_queue_messages_acked_total`, `rabbitmq_detailed_queue_messages_redelivered_total`, and `rabbitmq_detailed_queue_exchange_messages_published_total`; verify the pinned broker’s endpoint output before provisioning queries. Queue-regex filtering is documented currently but may not exist in the selected image. Fall back to vhost/family filtering plus scrape metric relabeling, acknowledging that relabeling does not reduce broker serialization cost.
- **Ready** = waiting for broker delivery; **unacked** = delivered but not acknowledged. A durable consumer can acknowledge after persisting into the inbox while business handling is still pending. Broker ack rate is not business completion rate.
- **Wolverine inbox/outbox/scheduled gauges** describe persisted envelopes at a later/earlier stage. Do not sum them with Rabbit backlog and claim a unique-work count: overlap/inflight stages, retry duplicates and fan-out break that interpretation. Never sum duplicate cluster-wide gauges emitted by every node; identify owner/scope and use one authoritative measurement.
- Separate retry attempts, Rabbit redeliveries, Wolverine error-store depth/new errors and age, deliberate replay, transient failures and final business failure. Rabbit native DLX panels are “not configured” for these listeners; a zero DLX is not proof of no failures.
- **Oldest-ready-message age is not verified as available from these broker metrics.** Do not consume/requeue or “peek” with the management get API to manufacture it: that changes queue order/load. If a pinned queue type exposes a non-destructive head timestamp, validate its semantics then expose `banking.rabbit.ready.oldest.age` as a proposed gauge. Otherwise show **unavailable**, alongside outstanding-age, inbox/outbox-age and observed ingress-to-handler wait. A probe/sentinel gives sentinel delay, not the oldest message’s age. Queue depth divided by throughput is only a heuristic, not measured age.
- Handler duration, envelope send-to-handled effective time, backend commit, projection progress and client-observed visibility each need separate panels. Effective time can include outbox/broker/inbox/retry time but excludes a later async projection; it is not a full banking SLO.

**Clock limitations:** worker HTTP/full observation durations use a monotonic clock on their owning worker. Cross-host envelope/app timestamps require synchronized clocks, recorded offset bounds, and careful event timestamp semantics. Negative/unreasonable waits are flagged clock-invalid, not clamped into attractive latency plots. Prefer per-stage spans/local monotonic intervals; do not subtract percentile charts to derive “queue p95.” `LastProjectedAt` in current TrialBalance projection is the source event timestamp, not wall time when projection applied it.

**Drain/reconciliation:** after stopping arrivals, compare scheduled, unique submitted, accepted/uncertain/rejected, committed and visible ledgers. Retry uncertain POSTs with the original key; do not allocate replacement operations. Wait up to a proposed 120-second drain budget for relevant ready/unacked/inbox/outbox to reach their baseline and all accepted operations to become visible. Check error storage and fixed projection targets. Then query authoritative tenant-owned evidence to classify completed, missing, late, duplicate/conflicting and rejected work, including uncertain submissions that actually committed. A timeout is a deadline breach even if it later reconciles.

No “passed” report if any IDs remain unclassified, accepted work is missing, extra effects exist, or projection targets remain unmet. Save both pre-drain and final counts/latencies. Do not treat DFrame `/api/isrunning=false` as a drained banking system.

## 8. Dashboard and queries

Use a fixed **Core banking load tests** dashboard. Variables select workflow, tenant, worker slot and profile. A live “current run” link comes from the coordinator’s saved start/end timestamps and Grafana annotations. Run ID/configuration lives in a JSON manifest and annotation text, **not a time-series label or resource attribute converted to labels**. One run lock per SUT; old-run selection opens an absolute time range from its manifest. PromQL rate windows must stay inside measured phases; all-run counts use a fixed start/end delta or ledger, not a rolling rate.

Proposed rows:

| Row | Panels |
|---|---|
| Run contract | Mode, fixture/version, worker count, declared target/concurrency, phase annotations, deadlines, validity banner, manifest link. |
| Offered versus achieved | Scheduled/submitted POSTs, HTTP attempts/accepts, committed and visible operations/s; target ratio only for rate-targeted profiles; generator schedule delay/dropped arrivals, inflight clients. |
| User-visible latency | HTTP and business/read-visible p50/p95/p99 separately; successful sample counts, timeout/cancel/error fractions, overflow, late completions and outstanding work. |
| Queued work | Ready/unacked per workload queue, publish/deliver/ack/redelivery rates, consumers; durable inbox/outbox/scheduled and error-store depth/age; unavailable-oldest-ready warning. |
| Backend/projections | Handler/effective time, failures/retries, exact business commits, projection position gap/freshness and completion-observer delay. EOD projection panels explicitly N/A. |
| Generator/controller/observer | Per-process CPU/RSS, GC/allocations/pauses, thread-pool queue, sockets/network/client connections/concurrency/HTTP queueing, scheduling delay, progress reporting settings and observer request/time/error/staleness. |
| Shared infrastructure | SUT processes, Rabbit memory/disk alarms/FDs, PostgreSQL CPU/IO/connections/lock wait/query time, Collector CPU/RSS/export pressure/drops, Prometheus scrape time/errors. Attribute host-only signals as host-only. |
| Drain/correctness | Accepted-not-visible count, oldest unresolved age, terminal counts, late/missing/duplicates, balanced-journal/tenant-isolation reconciliation. |

### Aggregation examples

The `loadtest_*` names are **proposed expected exports** under the stated translation strategy, not scraped/verified names. Materialize/approve an exported metric inventory during the spike. The `banking_wolverine_*` names below are **proposed recording-rule aliases** after verifying Wolverine units/labels, not native instruments.

```promql
# Unique offered/accepted/visible throughput; rate before sum handles worker restarts.
sum by (workflow, stage) (
  rate(loadtest_operations_total{tenant=~"$tenant",workflow=~"$workflow"}[$__rate_interval])
)

# Global target: runner alone emits this gauge (do not duplicate it per worker).
max by (workflow) (loadtest_target_rate{workflow=~"$workflow"})

# Global p95 read-visible duration: merge histogram buckets, never average worker p95s.
histogram_quantile(0.95,
  sum by (le, workflow) (
    rate(loadtest_business_duration_seconds_bucket{
      workflow=~"$workflow",tenant=~"$tenant",stage="read_visible"
    }[$__rate_interval])
  )
)

# Failed HTTP-attempt fraction; unique operation failures are a different denominator.
sum by (workflow) (
  rate(loadtest_http_attempts_total{outcome!="success"}[$__rate_interval])
)
/
clamp_min(sum by (workflow) (
  rate(loadtest_http_attempts_total[$__rate_interval])
), 0.001)

# Broker detailed gauges: preserve queue identity, one scrape per node.
sum by (vhost, queue) (
  rabbitmq_detailed_queue_messages_ready{queue=~"finance.account-transactions|finance.eod"}
)
sum by (vhost, queue) (
  rabbitmq_detailed_queue_messages_unacked{queue=~"finance.account-transactions|finance.eod"}
)
sum by (vhost, queue) (
  rate(rabbitmq_detailed_queue_messages_acked_total{
    queue=~"finance.account-transactions|finance.eod"
  }[$__rate_interval])
)

# Native Wolverine millisecond histogram normalized to seconds by a recording alias.
# Preserve native "le" buckets in the alias: divide resulting quantile by 1000.
histogram_quantile(0.95,
  sum by (le, service_name, message_type) (
    rate(banking_wolverine_execution_milliseconds_bucket[$__rate_interval])
  )
) / 1000

# CPU cores consumed, NOT percent until divided by assigned CPU budget.
sum by (component_role, worker_slot) (
  rate(loadtest_process_cpu_time_seconds_total[$__rate_interval])
)
```

Label names `service_name`/`message_type` in the alias are also proposed normalized labels. Validate finite message/queue labels, and exclude CritterWatch/control messages from workload throughput. Use `sum` for independent per-worker outstanding counts, `max` for one replicated authoritative gauge only when its replication semantics are established, and never use `rate` on queue gauges. Missing telemetry must display “no data/invalid,” not `or vector(0)` green.

**Timeout censoring:** successful completion histograms exclude unresolved operations and therefore bias low under overload. Show deadline-exceeded counts, final completion ratio and an all-terminal outcome view beside them. Do not invent latency by inserting every timeout at exactly its timeout threshold into a successful histogram. Keep elapsed-to-timeout separately and record late success once with its actual observed latency/deadline flag. Polling gives an upper-bound observation time with an interval between last-not-visible and first-visible; save that bound and poll resolution in results.

**Load model caveats:** native closed-loop DFrame slows arrivals when SUT/observer latency grows, potentially hiding backlog and coordinated omission. For the first profile, await full completion inside `ExecuteAsync` and label it **closed full-business journey**. It is useful for correctness/latency but not proof of behavior at a fixed offered RPS.

A later **custom paced/open-model profile** must schedule against monotonic intended arrivals, submit independently of completion, use bounded client concurrency and pending observer state, record schedule delay/dropped arrivals, and provide intended-arrival → visibility latency alongside actual-submission → visibility. Waiting for a free slot and shifting the next planned arrival is not an open model. If overload prevents submissions, mark generator-limited/invalid for capacity claims, not “target achieved.” Any correction to coordinated omission must be explicitly documented; DFrame’s native summaries do not establish one. See [Prometheus histogram aggregation guidance](https://prometheus.io/docs/practices/histograms/).

## 9. Harness impact: experiments, not causal guesses

CPU correlation on one laptop is insufficient to attribute SUT slowdown to DFrame. Record machine/OS/container runtime, assigned cores/memory, broker/DB/service settings, stream lengths, dataset size, network path, warm-up and telemetry/reporting configuration. Freeze SUT code/configuration across each comparison.

Use at least **five comparable repeats** per condition, alternate/randomize order, reset owned fixtures, warm caches consistently, and report median plus spread/confidence uncertainty (not only the best run).

| Controlled comparison | What it can establish |
|---|---|
| SUT idle, harness absent vs controller/workers/observer connected but not submitting | Idle CPU/RSS/network/GC overhead and background observability/control traffic. Keep SUT query activity identical. |
| Same offered workload, metrics-only vs traces/logs/full telemetry | Incremental instrumentation/export overhead. A telemetry-off run needs external CPU measurement and client ledger/timestamps so comparison remains possible. Separate harness telemetry from SUT telemetry toggles. |
| Same accepted traffic, observer off/sampled vs full bounded completion observer | Observer GET/query/fence contention and CPU/IO impact. Off/sampled runs retain end-of-run reconciliation; cannot claim identical per-operation visibility measurement. |
| Same worker topology, alternative progress batch settings | DFrame reporting overhead/freshness trade-off, control bytes/CPU and achieved request rate. |
| Same SUT, colocated vs isolated generators/controller/observer | Shared CPU/memory/socket/network contention; account for changed network latency. Similar end-to-end rates alone do not isolate network effects. |
| 1 vs 2 vs 4 isolated worker processes, same global target | Generator headroom and controller/reporting bottlenecks without increasing demand. |

Start at a small proposed target (e.g. 10 logical operations/s where a paced implementation exists), then stepped plateaus rather than an immediate stress storm. Native runs specify concurrency/count/duration and measure achieved rate; their configured concurrency is not an arrival rate.

**Proposed validity/acceptance gates — negotiable, not existing SLOs:**

- Normal functional runs: zero duplicate business effects, missing accepted operations, unauthorized/cross-tenant effects, or unexplained errors; 100% terminal reconciliation.
- For a calibrated nonsaturated plateau: HTTP p95 ≤ 500 ms; deposit commit/read-visible p95 ≤ 5 s, EOD audit visibility p95 ≤ 2 s; ≥ 99% accepted work visible within 30 s, all accepted work reconciled within 120 s drain. Report timeout denominator and failed operations even when percentiles pass.
- Rate-targeted profile: achieved unique submissions within ±5% of target for each steady one-minute window; scheduling-delay p99 ≤ 50 ms, zero dropped planned arrivals. Closed profiles are exempt from that rate claim, not auto-passed.
- Generator headroom: no swap/throttling/socket exhaustion; sustained assigned CPU below 70%, scheduling/HTTP client queueing within gates; observer backlog stable and observer last-success age < 2 poll intervals. These are warning/invalid-run thresholds to calibrate, not universal hardware truths.
- Measurement overhead goal: ≤5% relative change in median achieved throughput and p95 business latency between controlled telemetry/observer conditions, with spread reported; idle harness consumes <2% of the measured host’s CPU budget. An ambiguous difference inside experimental noise is inconclusive, not zero overhead.
- No telemetry loss, failed required scrapes, controller/worker restart/disconnect, missing stage accounting, overflow beyond configured client/observer bounds, clock-invalid decomposition, or uncontrolled shared-host activity during a claimed valid run.
- A deliberate backlog drill must visibly increase ready **or** durable inbox (depending on acknowledgment timing), oldest unresolved/wait time, and accepted-minus-visible work, then recover after consumer restoration. Use an explicitly controlled local listener/consumer pause with low bounded submissions, preserving health/accounting; do not promise a particular pause API before verification. A stress run intentionally exceeding thresholds is reported as an overload experiment, not a passing capacity baseline.

If colocated controls differ materially from isolated controls, retain colocated mode for demos and use isolated runs for capacity comparisons. Do not “subtract harness CPU” from SUT latency or present a dashboard correlation as causal attribution.

## 10. Phased file-level implementation plan

This plan records the original proposed scope. Several paths and capabilities
have since been implemented, but phase exit evidence is incomplete as noted in
the status update below.

| Phase / owner | Scope and candidate files | Exit evidence |
|---|---|---|
| 0 — hosting spike (Platform + Backend review) | Apply the selected per-host MessagePack 3.1.12 overrides and private AppHost references to DFrame 2.0.0 net10 controller Web SDK/worker Generic Host projects. Scratch restore/build already passed; validate actual hosting, static assets and OTEL 1.20.0 integration. | Actual project graph restores/builds with the expected per-process versions; UI/static assets, HTTP/2 worker registration, live RPC serialization, single checked HTTP operation, export inventory, cancellation/partial reporting and shutdown tested. |
| 1 — opt-in topology (Platform) | `src/CoreBanking.AppHost/Program.cs`, its csproj, controlled package entries; new controller/worker hosts under `tests/CoreBanking.LoadTests.Controller/` and `.Worker/`; `infra/load-testing/otel-collector.yaml`, `prometheus.yaml`, Grafana datasource/provider files and `dashboards/core-banking-load-tests.json`. | Normal AppHost unchanged when disabled; enabled resources healthy, correct network references, no exposed secrets, no automatic load, one-click dashboard and working traces. |
| 2 — scenarios/correctness (Backend + Tester) | Shared workload/fixture/client/ledger code under `tests/CoreBanking.LoadTests/`; `DepositToFinance.cs`, `EodAuditJob.cs`, `FixtureSeeder.cs`, `CompletionObserver.cs`; `scripts/load-testing/run.*` and manifest/profile definitions. Finance feature probe and Accounts visibility probe only if needed. | Exact key-preserving retry/dedup, two-tenant fixtures, matching journals/jobs/read visibility, canceled/uncertain submissions and final reconciliation tests. |
| 3 — telemetry/dashboard (Platform + Backend) | ServiceDefaults registration; Accounts/Finance persistence OTEL options; version-validated service-owned pending/projection observations; custom histogram views, labels, Collector transformations/recording rules. | Captured `/metrics` samples and approved units/types/labels; PromQL queries tested on actual samples, queue/inbox distinction, observer overhead visible, no per-run cardinality. |
| 4 — calibration/backlog drill (Tester) | Small declared profiles and comparison runner; extend run report with validity gates, uncertainty and pre/post-drain counts; do not gate normal unit tests on unstable performance thresholds. | Repeated comparable baselines, bounded consumer-pause/recovery evidence, idle/telemetry/observer/isolation controls. No lost work; invalid runs clearly rejected. |
| 5 — optional arrival-rate/scale-out (Architect review) | Custom scheduler + target distribution, remote worker/issuer/network instructions, controlled resource budgets. | True intended-arrival schedule tested; capacity ceiling/headroom demonstrated; generator-limited runs distinguished from SUT limits. |

Keep harness assemblies out of production service dependencies; business contexts continue owning contracts and persistence. Preserve the selected transitive dependency isolation in the actual AppHost graph and keep controller/worker on the same MessagePack version. Do not introduce a solution-wide MessagePack upgrade.

Add a concise run/interpretation guide under `docs/validation/` and update the proposal/run indexes when implementation is approved. Use existing test tooling for admission/idempotency/tenant correctness; new performance runs are manually opt-in initially. Performance automation comes after repeatability, not before.

## 11. Risks, open questions, and decision boundary

- **Remaining runtime checks:** scoped MessagePack isolation has passed scratch restore/build checks on .NET 10. Validate live controller/worker RPC, Aspire resource discovery, and cancellation/report accounting next. The net8 library targets are not themselves a compatibility concern.
- **Completion observation dominates work:** current trial-balance history queries and full account transaction histories grow. Batched context-owned probes and bounded pools reduce—but do not eliminate—observer overhead; measure it.
- **EOD interpretation:** current EOD only persists an audit marker. If the intended “key workflow” means real daily accrual, replace scenario B in a separately reviewed extension using actual accrual completion evidence; do not modify banking behavior merely to make a benchmark impressive.
- **Backlog hiding:** durable inbox acknowledgment, retries, async projections and censored closed-loop timings make HTTP/queue-only dashboards misleading.
- **Cardinality/exporter drift:** verify .NET, Wolverine, Marten, Collector and Rabbit exporter names/units in the pinned runtime. Current official docs are guidance, not proof of this repo’s scrape output.
- **Shared development machine:** benchmark results may be inconclusive without isolation and comparable controls. Remote workers require explicit routability/issuer configuration and operator ownership.
- **Operational scope:** retain CritterWatch, existing service identities, tenant boundaries and disposable local lifecycle. No production load, new shared business DB, full observability platform migration, or unrelated infrastructure upgrade.

**Proceed with phases 0–3 first.** Accept DFrame as the scenario/control layer only if the compatibility/accounting gates pass; own business completion and OTEL instrumentation explicitly. If a strict open-arrival model is required immediately and custom scheduling cost is unjustified, reassess the driver rather than relabel native closed DFrame loops as open load.

## 12. Proposal verification

Research used upstream README, tagged source/project targets, release metadata and current master revision; current repository endpoints, queue routing, handlers, projections, authentication, fixtures, reset docs, AppHost and telemetry configuration; and official Aspire/OTEL/RabbitMQ/Prometheus/Grafana/Marten/Wolverine documentation linked above.

The first local implementation now exists in this worktree. DFrame controller and
worker projects use MessagePack 3.1.12 in isolation; AppHost, services, and the
central package pin retain 2.5.307. Load mode is Development-only, opt-in, and
does not launch traffic automatically. The implemented scenarios are closed-loop:
deposit admission through matching Finance journal and Accounts transaction
visibility, and Finance EOD admission through exact audit-job persistence only.
The latter is **not** full EOD business processing.

The worker and AppHost have built successfully; six focused load-test tests
pass. The final project assets retain MessagePack 2.5.307 in AppHost/tests and
3.1.12 in each DFrame process. An isolated runtime smoke confirmed the controller
UI returns HTTP 200, one worker connects over the explicit HTTP/2 control port,
the controller is idle with zero results, and the 0.140.0 Collector exports
controller/worker process CPU/RSS series at its Prometheus endpoint. This smoke used dummy
credentials and generated no banking requests.

Prometheus/Grafana provisioning loaded in containers and all 23 dashboard
PromQL expressions parsed successfully; collector scrape targets were healthy.
RabbitMQ targets were down because no banking topology was started, and
RabbitMQ/Wolverine/Marten metric families remain unverified. Actual deposit/EOD
business requests, DFrame cancellation/partial-run reconciliation, repeatability,
and performance calibration remain unverified. No actual banking load was
executed and no benchmark or overhead claim is made. Strict open-model
scheduling, remote workers, automatic fixture seeding, and calibration remain
later work.
