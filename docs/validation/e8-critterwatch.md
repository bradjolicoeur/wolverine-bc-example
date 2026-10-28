# E8 CritterWatch validation and recovery demo

This document preserves the E8-S1 compatibility and runtime evidence below,
then records the E8-S2 development-only retry demo.

## Compatibility comparison

Compared with the public [Fleet.RabbitMq reference](https://github.com/JasperFx/CritterStackSamples/tree/6a4a6dfbb0af7566aa9f1197de1652aa03b71335/critterwatch/Fleet.RabbitMq) at commit `6a4a6dfbb0af7566aa9f1197de1652aa03b71335` (2026-10-27):

- The reference pins `CritterWatch` and `Wolverine.CritterWatch` at **1.0.1**, and its console directly references `CritterWatch`, `WolverineFx.RabbitMQ`, and `WolverineFx.RuntimeCompilation`.
- The reference central versions use WolverineFx **6.30.0** (the CritterWatch 1.0.1 package dependency starts at 6.29.1), Marten **9.29.0**, and JasperFx **2.55.0**.
- This sample directly pins `CritterWatch` / `Wolverine.CritterWatch` **1.0.1**, WolverineFx **6.51.1**, Marten **9.50.3**, and JasperFx **2.90.2**. The five service hosts resolve their WolverineFx packages at 6.51.1. The console initially resolved `WolverineFx.Http.Marten` and `WolverineFx.SignalR` at 6.29.1 alongside the rest of the 6.51.1 line; central transitive pins now align those packages at **6.51.1** too. The resolved package assets show no mixed WolverineFx versions within any of these six hosts.
- The reference uses `ListenOnlyAtLeader()` on its console listener. This app disables cluster partitioning (`enableClusterPartitioning: false`); in a keyless Aspire run that leader-gated listener left the shared `critterwatch` queue without an active consumer. The single-console listener now uses `ProcessInParallelWithNativeAcks()` without leader gating. Its active consumer and telemetry persistence are covered by the focused runtime test.
- On the pinned package set, an Aspire cold start did not create the console's `mt_events` table without resource setup. Adding `builder.Services.AddResourceSetupOnStartup()` before building the console initialized the schema; the runtime test now checks the table and persisted event count in the separate `critterwatch` database.

The reference sample's versions are comparison points, not required upgrades. No CritterWatch package upgrade was needed; the two transitive WolverineFx pins close the in-process version gap while preserving the repository's existing Wolverine 6.51.1 line.

## Configuration verified

- The console reads the dedicated `critterwatch` database, calls `AddCritterWatch` and `UseCritterWatch`, and listens on the shared `rabbitmq://queue/critterwatch` queue. Console and service transports all disable RabbitMQ's native dead-lettering for these shared-broker queues.
- Each monitored service advertises its own `ServiceName` and unique control URI: `CoreBanking.Accounts.Api` → `rabbitmq://queue/accounts`, `CoreBanking.Accruals.Service` → `rabbitmq://queue/accruals`, `CoreBanking.Finance.Service` → `rabbitmq://queue/finance`, `CoreBanking.Party.Api` → `rabbitmq://queue/party`, and `CoreBanking.Products.Service` → `rabbitmq://queue/products`. All five publish to the shared telemetry queue. Their `EnableEventStoreExplorer` opt-ins are explicit; the Aspire demo uses synthetic-only data.
- The AppHost provisions PostgreSQL databases for the console, each service master, and each bank tenant, and passes explicit database/broker references and readiness dependencies. Tenant connection names and registry values are propagated explicitly; Aspire does not infer Marten's tenant mapping.
- Optional licensing reads the normalized configuration key `JasperFx:LicenseKey` and maps it to `JASPERFX__LICENSEKEY` for every child `ProjectResource`. With no key, this code adds no environment override. A separate in-memory configuration test uses only an isolated sentinel; no real key was read or logged.

## Runtime evidence and limits

The focused Aspire test ran with `JASPERFX__LICENSEKEY` removed from the test process environment. It observed all five service identities and all five control URIs in `GET /api/critterwatch/services`, an active console consumer on the shared telemetry queue, all six expected queues declared without an `x-dead-letter-exchange`, and persisted events in the console database's `mt_events` table. The dashboard/API state and persistence checks are stronger evidence than the SPA root response alone.

The control-queue URIs and broker declarations are verified, but the management API showed no active consumer details on those five queues in this keyless smoke run. No operator command was sent, so licensed control-action delivery is **not** verified. The smoke test also does not query customer event payloads or tenant-scoped projection details through the Event Store Explorer; its opt-in is verified from service configuration, while the console's own telemetry event persistence is verified at runtime. Do not infer that viewing synthetic Party profiles makes real personal data safe: the existing Party profile masking is an API boundary, not encryption. Never use real PII in this demo.

The public SPA/API baseline succeeds without a license key. This run does not establish that paid actions are available or unavailable, and it does not exercise action handlers.

## Targeted validation

```bash
dotnet restore CoreBanking.slnx
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity minimal -p:NoWarn=NU1507
env -u JASPERFX__LICENSEKEY PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName~CritterWatchConfigurationTests|FullyQualifiedName~CritterWatchReceivesAllMonitoredServiceRegistrations|FullyQualifiedName~CritterWatchConsoleRespondsWithoutCommercialLicense' \
  --verbosity quiet --logger 'console;verbosity=detailed'
```

The focused selector passed **4/4** tests: two isolated license-configuration tests and two console/telemetry smoke tests. The test-project build succeeded.

`NU1507` is the repository's existing central-package/multiple-source restore warning. The AppHost also emits the existing `ASPIRE010` warning because its CLI bundle is disabled. E8-S1 validation is limited to these focused tests; the full suite and licensed actions were not run.

## E8-S2 operations and failure recovery

### Stable identities and observability boundaries

| Surface | Stable identifier | What it establishes |
| --- | --- | --- |
| Aspire resource | `finance-service`, `accruals-service` | Process/resource state and configured `/health` probe; not message-consumer health |
| CritterWatch service identity | `CoreBanking.Finance.Service`, `CoreBanking.Accruals.Service` | Service telemetry and service-to-control-queue registration |
| CritterWatch control URI | `rabbitmq://queue/finance`, `rabbitmq://queue/accruals` | Telemetry/control queue identity; not the business queue name |
| Finance Rabbit listener | `finance.eod` | Durable EOD command inbox; retry is applied to this queued request |
| Accruals Rabbit listener | `accruals.account-events` | Accounts event consumer; the manual daily-run command is durable local processing, not this Rabbit listener |
| Wolverine error storage | `wolverine_dead_letters` in the relevant Finance/Accruals message store | Durable failed envelopes after retry exhaustion; Rabbit native DLX is disabled |
| Business event stores | `finance-demobank`, `accruals-demobank`, `accounts-demobank` | EOD audit, accrual batch, account accrual and GL journal events |
| Projection/API state | Finance `GET /api/finance/trial-balance`; Accounts `GET /api/accounts/{id}/transactions` | Projection positions, freshness, and projected synthetic postings |

Expected inspection surfaces are the CritterWatch service inventory
(`GET /api/critterwatch/services`, which E8-S1 queried), the Aspire-linked
RabbitMQ management Queues/Consumers view, Wolverine backlog/error storage, the
CritterWatch Event Store Explorer (synthetic data only), and the service APIs
for business events/projection watermarks. E8-S1 did not establish active
consumer details from the keyless CritterWatch management API or inspect
tenant-scoped event payloads/projection views through Event Store Explorer.
Use Rabbit management for listener state and the tested service APIs/Postgres
event/error tables for those remaining checks; do not claim a screen reports
state that was not verified.

Verify Wolverine backlog/error storage and Marten event/projection state
independently: a green HTTP health probe does not mean a Rabbit listener is
consuming, an empty Rabbit queue does not prove Wolverine has no durable
errors, and a caught-up projection is not a CritterWatch service-health claim.

The service/control identifiers and database names are stable in E8-S1. The
`finance.eod` and `accruals.account-events` business-queue names come from the
service listener configuration; `finance` and `accruals` are the CritterWatch
control URIs. The demo does not fabricate queue metrics or claim that a
license-gated dead-letter action was exercised.

### Fault controls and deterministic retry

`DemoFaults:Enabled` defaults to `false` in AppHost configuration. AppHost only
passes the opt-in to Finance and Accruals when AppHost itself is running in
Development; each service independently checks its environment and the same
explicit option. The controls are mapped only in Development, require the
bank-scoped `ops` policy, and accept a single in-memory one-shot fault. Finance
scopes its fault to the authenticated bank's next EOD request. Accruals scopes
its fault to a requested bank/date's stable daily run key. An already-armed
fault cannot be re-armed; process restart clears the in-memory arm and returns
the switch to its safe, disarmed state.

With an `ops` token, the protected controls are:

- `POST /api/dev/faults/eod`, then `GET /api/dev/faults/eod` for switch state.
- `POST /api/dev/faults/accruals/daily` with `{"businessDate":"YYYY-MM-DD"}`,
  then `GET /api/dev/faults/accruals/daily` for switch state.

Without both the Development environment and `DemoFaults__Enabled=true`, these
routes are not mapped. In non-Development they cannot be enabled by setting the
configuration value alone. The handler logs only a generic one-shot fault
message; no account, amount, job id, tenant, actor or credential is logged.
`DevelopmentDemoFaultException` has a bounded Wolverine cooldown retry policy
and then moves to durable error storage if all retries are exhausted. The demo
throws once before a business write and expects the same durable request to
retry successfully.

The EOD request returns **202** immediately. Its GET endpoint becomes available
once `EndOfDayRunStarted` is committed; this is an accepted-job audit record,
not the progress state of a multi-step daily close. The Accruals HTTP daily-run
request is separate. Its batch event stream, the one account accrual event,
one balanced GL journal, the projected account transaction and a current
Finance trial balance are the evidence for successful completion. A repeated
stable daily run key is idempotent; this does not depend on a CritterWatch
replay action.

### Targeted validation

Check the fixed Aspire ports and Podman state are free before running this
selector; the Aspire collection owns those singleton resources while the test
runs. Do not interrupt an existing AppHost. With local Podman available:

The final successful build and test commands actually executed were:

```bash
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity minimal -p:NoWarn=NU1507

env DemoFaults__Enabled=true "PATH=/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName~DevelopmentFaultSwitchTests|FullyQualifiedName~DevelopmentFaultDemoRetriesEodAndAccrualWithoutDuplicatingAccountOrLedgerEffects|FullyQualifiedName~DevelopmentFaultRoutesRequireTheExplicitOptIn|FullyQualifiedName~DailyRunsUseImmutableProductVersionsActualDayCountAndRoundingAndReplayOnce' \
  --verbosity quiet --logger 'console;verbosity=detailed'

env -u DemoFaults__Enabled "PATH=/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName~DevelopmentFaultRoutesRequireTheExplicitOptIn' \
  --verbosity quiet --logger 'console;verbosity=detailed'
```

The enabled selector passed **9/9** tests:

| Test | Cases | Evidence |
| --- | ---: | --- |
| `DevelopmentFaultSwitchTests.Fault_switch_requires_development_and_explicit_configuration` | 4 | Development enabled/disabled, Production enabled, Staging enabled |
| `DevelopmentFaultSwitchTests.Disabled_fault_switch_cannot_be_armed_or_consumed` | 1 | Disabled switch cannot inject |
| `DevelopmentFaultSwitchTests.Fault_switch_is_scoped_and_consumed_once` | 1 | Target scoping and one-shot consumption |
| `AccrualBatchTests.DevelopmentFaultDemoRetriesEodAndAccrualWithoutDuplicatingAccountOrLedgerEffects` | 1 | Real Aspire EOD/accrual retry, single effects and projection completion |
| `AccrualBatchTests.DailyRunsUseImmutableProductVersionsActualDayCountAndRoundingAndReplayOnce` | 1 | Existing real Aspire stable-key replay/idempotency test |
| `AccrualBatchTests.DevelopmentFaultRoutesRequireTheExplicitOptIn` | 1 | Enabled routes reject anonymous GETs with 401; does not itself test role/tenant authorization |

Each fault counter advanced exactly once; EOD
and accrual state completed; the account projection and Finance trial-balance
projection caught up; the account accrual and GL journal each had one event.
The disabled selector passed **1/1** Aspire test and checks both Development
fault routes are absent with the AppHost's default configuration. The existing
`AccrualBatchTests.DailyRunsUseImmutableProductVersionsActualDayCountAndRoundingAndReplayOnce`
scenario verifies stable-key rerun does not add account or Finance events.
The targeted test-project build completed with **0 errors** and one existing
`ASPIRE010` warning (CLI bundle disabled). Both Aspire runs started with the
fixed ports and Podman resources free; after each fixture shutdown, `podman ps
-a` was empty and the checked ports were clear.

An earlier enabled selector also passed **7/7**, before the route-visibility
case and existing stable-key replay case were added to the final selector:

```bash
env DemoFaults__Enabled=true "PATH=/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName~DevelopmentFaultSwitchTests|FullyQualifiedName~DevelopmentFaultDemoRetriesEodAndAccrualWithoutDuplicatingAccountOrLedgerEffects' \
  --verbosity quiet --logger 'console;verbosity=detailed'
```

The same build command above was used during compile/fix iterations; those
initial failures were corrected before successful validation. An initial
attempt at the 7-case command used unquoted `PATH=/opt/podman/bin:$PATH` and
failed in `env` before any tests ran; the quoted command above succeeded.
These are not additional distinct tests beyond the final nine.

**E8-S2 remains partially complete:** the plan leaves its restart acceptance
and restart-verification task open. Evidence needed is an isolated,
fixture-owned in-flight service restart with the same durable stores, eventual
completion, and single Account/GL effects after recovery.

This does not test a service restart during an in-flight job, a persistent
outage exhausting retries, CritterWatch's paid replay/discard actions, or a
license-gated console screen. Those remain outside the verified demo. The
read-only console and keyless limitations documented under E8-S1 still apply.

### In-flight restart probe (2026-10-28)

**Blocked; restart acceptance remains open.** `AspireFixture` owns a
`DistributedApplication` and disposes that entire application after its
serialized collection, but has no existing resource-specific restart helper.
The installed Aspire Hosting **13.6.1** API exposes
`ResourceCommandService.ExecuteCommandAsync(resourceId, commandName, token)`
and `ResourceNotificationService.WaitForResourceAsync(...)`. These allow a
test to request stop/start for its own `finance-service`, without issuing
shell kills, touching user-owned processes, or restarting Postgres/RabbitMQ.
The existing `AccrualScheduleRestartTests` instead restarts an in-process
schedule-only probe host with an isolated schema; it does not restart the
banking service or demonstrate Account/GL effects.

A bounded experimental test used those resource-specific APIs with the
following sequence:

1. Confirm Podman had no containers and ports 15888, 18080–18083 and
   18085–18087 had no listeners; start the ordinary test-owned Aspire fixture.
2. Open a test-owned PostgreSQL transaction in `finance-demobank` and take
   `LOCK TABLE mt_events IN SHARE MODE`. This blocks event writes without
   changing schemas, inserting synthetic stored events, or blocking durable
   inbox commits.
3. Open one synthetic account through the normal authenticated API, capturing
   its genuine broker envelope through the existing `DurabilityProbe`.
4. Assert that exact envelope id exists in `wolverine_incoming_envelopes` with
   status other than `Handled`, and that `pg_blocking_pids` reports a database
   operation blocked by this test connection. Assert no Finance event has
   committed for the account. These pre-stop assertions passed.
5. Request `KnownResourceCommands.StopCommand` for the fixture's
   `finance-service`. Aspire returned `Success=false` with
   `Failed to stop resource 'finance-service-aetdgzex'.`
   The test failed at this command-result assertion; it did **not** establish
   an `Exited` state, start a replacement service, or verify post-restart
   effects/projection completion. The generated resource suffix is incidental,
   not a stable operator identifier.
6. Release the test-owned lock in `finally` and let normal fixture disposal
   clean up. Afterwards `podman ps -a` was empty and all checked ports were
   clear. No external processes/containers were stopped.

Commands actually run for this probe:

```bash
dotnet build tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --verbosity quiet -p:NoWarn=NU1507

env -u DemoFaults__Enabled "PATH=/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName~FinanceServiceRestartTests' \
  --verbosity quiet --logger 'console;verbosity=detailed'
```

The final probe build succeeded with **0 errors, 1 existing `ASPIRE010`
warning**. The first compile also surfaced three existing Accruals nullable
warnings and two obsolete-API warnings in the experiment; the latter were
corrected before the final build. The runtime selector failed **1/1**
(`PendingFinanceInboxSurvivesServiceRestartWithoutDuplicateAccountOrJournal`,
about 25 seconds; about 59 seconds including fixture lifecycle).

The failing experimental test was removed rather than adding a failing or
skipped regression to the suite. That selector documents the attempted
experiment, not a currently available test. Existing retry/replay tests remain
unchanged and do not count as restart evidence.

The available command result does not explain why stopping failed. Further
work needs bounded, sanitized Aspire/DCP lifecycle diagnostics establishing
whether this pinned harness can stop a database-blocked service, followed by
a successful isolated stop/start against unchanged message/event stores.
Required acceptance evidence remains the same pending envelope id before and
after a confirmed stopped state, eventual handled state, exactly one Account
effect and one balanced GL journal after recovery and duplicate delivery, and
completed projection watermarks. Do not work around the failed lifecycle
command by killing external processes or adding production fault/shutdown
endpoints. No production code, fixture-wide lifecycle behavior, or dependencies
were changed for this probe.
