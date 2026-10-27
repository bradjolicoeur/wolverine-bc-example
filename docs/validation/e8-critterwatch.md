# E8-S1 CritterWatch validation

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
