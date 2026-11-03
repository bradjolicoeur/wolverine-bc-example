# E13: CritterWatch package upgrade and tenant progress verification

**Date:** 2026-11-03

**Scope:** stable CritterWatch/Wolverine/Marten package updates and verification
of per-database projection progress. No UI, API contract, business logic, or
tenant-security behavior was changed.

## Package selection

The previous live diagnosis in [E12](e12-fresh-clone-smoke.md) established
that the prior CritterWatch integration emitted synthetic, unqualified zero
progress for registered projections in a multi-database Marten store. This
upgrade installs the current stable CritterWatch release and a coherent
Wolverine/Marten dependency set; it does not add a local monitoring workaround.

| Package(s) | Previous | Selected | Reason |
|---|---:|---:|---|
| `CritterWatch`, `CritterWatch.Services`, `Wolverine.CritterWatch` | 1.0.1 | 1.1.1 | Latest stable CritterWatch packages found in public NuGet release metadata. |
| `WolverineFx` family (including HTTP, Marten, RabbitMQ, SignalR, runtime compilation and storage integrations) | 6.51.1 | 6.56.0 | CritterWatch 1.1.1's published nuspec declares WolverineFx 6.56.0; every WolverineFx package in each running service resolves to that same line. |
| `Marten` | 9.50.3 | 9.57.0 | Latest stable compatible Marten release; satisfies CritterWatch's 9.54.1 dependency and the updated Wolverine integration. |
| `Marten.AspNetCore` | 9.50.3 | 9.54.1 | Required by `WolverineFx.Http.Marten` 6.56.0. |
| `JasperFx`, `JasperFx.Events` | 2.90.2 | 2.98.0 in runtime-bearing service graphs | Resolved with Marten 9.57.0. |
| `JasperFx.SourceGenerator` | 2.90.2 | 2.96.0 | Resolved version required by the updated CritterWatch/Wolverine package set. |
| `Weasel.Core`, `Weasel.Postgresql`, `Weasel.Storage` | 9.45.1 | 9.48.0 | Resolved with Marten 9.57.0. |
| `Npgsql`, `JasperFx.RuntimeCompiler`, `MessagePack` | 9.0.4, 5.0.0, 2.5.307 | unchanged | Existing compatible pins; no unrelated dependency sweep. |

WolverineFx 6.61.0 was not selected: the CritterWatch release's declared
6.56.0 dependency line is the verified compatibility baseline used here, and
the request did not authorize assuming compatibility with a newer Wolverine
line without a separate compatibility check. `Directory.Packages.props` keeps
all direct WolverineFx package versions aligned. CritterWatch's declared
Marten minimum is 9.54.1; the selected direct pin, 9.57.0, satisfies it.

The resolved runtime graph was checked from the restored `project.assets.json`
files without exposing feed configuration or source URLs. Finance service
processes resolve `Wolverine.CritterWatch` 1.1.1, WolverineFx 6.56.0,
Marten 9.57.0, JasperFx/JasperFx.Events 2.98.0, JasperFx.SourceGenerator
2.96.0, and Weasel 9.48.0. The CritterWatch console resolves the same
WolverineFx, Marten and runtime JasperFx/Weasel versions, plus
`CritterWatch`/`CritterWatch.Services` 1.1.1 and `Marten.AspNetCore` 9.54.1.
Contract-only project assets independently resolve JasperFx/JasperFx.Events
2.96.0 because those project graphs do not include Marten; their compiled
assemblies are consumed by services that resolve 2.98.0. The full build and
test suite passed with that graph. `JasperFx.RuntimeCompiler` remains 5.0.0.
No NU1605/package-downgrade warning was observed.

## Verification

A fresh normal-profile local AppHost was started after confirming the test
ports were free. The optional CritterWatch license-key setting was explicitly
empty. Verification used read-only monitoring/API/DB observations and normal
synthetic bank workflows only; no licensed operator actions were invoked.

The verification produced distinct actual event/projection positions. DemoBank was
advanced by one event while HarborCU was not advanced:

| Tenant database | Before the single-tenant advance | After | Finance API |
|---|---:|---:|---|
| `demobank` | 2 | 3 | projection/event/target positions 3/3/3; current |
| `harborcu` | 2 | 2 | projection/event/target positions 2/2/2; current |

Direct reads of each tenant database's event/progression records agreed:
DemoBank's event maximum and the HighWaterMark, Statement, and TrialBalance
progression positions were 3; HarborCU's corresponding positions remained 2.
This confirms the unchanged tenant did not inherit DemoBank's progress and
neither tenant was reported as zero.

The read-only CritterWatch endpoint
`GET /api/critterwatch/services/CoreBanking.Finance.Service/shard-progression/health`
returned four Healthy projection rows. Each row carried its
`databaseIdentifier` (`demobank` or `harborcu`) and the matching sequence /
high-water position (3 or 2), rather than a tenant-less synthetic zero.

The CritterWatch Operations UI was also checked with the tenant selector
visibly set to `demobank`. It displayed high-water mark 3, two healthy
projections, max lag 0, and zero projection dead letters; its four shard rows
showed `demobank` at sequence 3 and `harborcu` at sequence 2. The table
continues to list both databases, and the summary high-water mark is the
maximum across databases, not a strictly selected-tenant value. Selection
does not filter every summary or shard row. The table's Tenant column is blank for these
database-keyed rows; the Database column is the identifying value. The
selected selector and both rows are visible in the sanitized session
artifact `e13-critterwatch-tenant-progression.png`.

The package update changed Wolverine's recurring-schedule timer default in a
way that made the existing two-minute recovery test use a non-durable timer.
`AccrualScheduleRestartTests` now explicitly selects `.UseScheduledMessages()`
for that schedule, preserving the test's durable-envelope/restart-recovery
purpose and its existing assertions. This is test setup only; production
schedule behavior was not changed. Wolverine 6.56.0 chooses timers for
recurrences with gaps under 15 minutes; the production daily and month-end
schedules have day-scale gaps and retain scheduled-message execution with
the existing PostgreSQL persistence integration.

Validation results after this adjustment:

| Gate | Result |
|---|---|
| Release solution build (`CoreBanking.slnx`, `--no-restore`) | Passed; 17 warnings, all existing NU1507 multi-source warnings. |
| Contracts tests | 64/64 passed. |
| CI fast selector | 124/124 passed. |
| Focused delivery/provenance/broker-isolation/recovery/month-end selector | 33/33 passed. |
| Focused recurring-schedule recovery regression | Passed. |
| Full `CoreBanking.Tests` suite | 369/369 passed, zero skipped; 12m34s. |

The full suite ran after the targeted schedule regression passed. No
NU1605/downgrade warning was reported, and no warning was suppressed.
These runs used finalized console summaries, not TRX files. Each summary
reported total, passed, failed, and skipped counts with exit code 0; every
total equaled its passed count and every failed/skipped count was zero.
Executed and not-executed counts are therefore derived, not separately
measured TRX counters.

## Cleanup and sources

The owned AppHost was stopped after the probes. Final checks found no
listeners on ports 18080–18087 or 15888 and no running Podman containers.
No volume reset or deletion was performed. No credentials, full request
envelopes, or user data were recorded here.

Public package metadata and release sources:

- [NuGet version metadata: CritterWatch](https://api.nuget.org/v3-flatcontainer/critterwatch/index.json), [Wolverine.CritterWatch](https://api.nuget.org/v3-flatcontainer/wolverine.critterwatch/index.json), [WolverineFx](https://api.nuget.org/v3-flatcontainer/wolverinefx/index.json), and [Marten](https://api.nuget.org/v3-flatcontainer/marten/index.json)
- [CritterWatch 1.1.1](https://www.nuget.org/packages/CritterWatch/1.1.1) and its [published nuspec](https://api.nuget.org/v3-flatcontainer/critterwatch/1.1.1/critterwatch.nuspec)
- [Wolverine.CritterWatch 1.1.1](https://www.nuget.org/packages/Wolverine.CritterWatch/1.1.1) and its [published nuspec](https://api.nuget.org/v3-flatcontainer/wolverine.critterwatch/1.1.1/wolverine.critterwatch.nuspec)
- [WolverineFx 6.56.0](https://www.nuget.org/packages/WolverineFx/6.56.0) and [Marten 9.57.0](https://www.nuget.org/packages/Marten/9.57.0)
- [WolverineFx.Http.Marten 6.56.0 nuspec](https://api.nuget.org/v3-flatcontainer/wolverinefx.http.marten/6.56.0/wolverinefx.http.marten.nuspec)
- [Marten 9.57.0 nuspec](https://api.nuget.org/v3-flatcontainer/marten/9.57.0/marten.nuspec)
- [CritterWatch release notes](https://critterwatch.jasperfx.net/releases/)

The runtime observations demonstrate correct tenant-database progress with
this package set and this local two-tenant fixture; they are not a claim about
unexercised tenancy modes or every production topology.
