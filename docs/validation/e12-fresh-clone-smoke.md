# E12 fresh-clone smoke

**Validated:** 2026-11-02

**Source commit:** `5e4ecda6cd982868cf1910946314fe1444d7f8d6` (`main`)

**Result:** The README build and AppHost command ran from a clean local clone.
All nine direct readiness probes returned HTTP 200, and the response-gated
first-account flow plus same-key replays passed **22/22 checks**. CritterWatch
was connected but **not all-green**: its Finance service was Critical with one
active alert and one dead letter. The store/projection view also did not match
the current Finance API result. These runtime observations are retained below;
they are not hidden by the passing API checks.

## Clone provenance and prerequisites

The clone was created with `git clone --no-local` from the local repository at
the source commit above. It was a newly created, clean clone with no `bin` or
`obj` directories before building. It was **not** fetched from GitHub: the
source checkout's branch was ahead of its remote-tracking branch, so this
validates the committed local HEAD, not remote availability or a clean
GitHub-origin clone.

The documented README prerequisites were present: macOS ARM64, .NET SDK
`10.0.401`, Podman `6.0.2`, and the already-running `aspire-rosetta` machine.
The host's NuGet package cache and Podman image cache were pre-populated; the
Podman cache already contained PostgreSQL `18.3`, RabbitMQ
`4.3-management`, and Keycloak `26.6.4`. No clean-machine, empty-cache, or
external-network-availability claim is made. No `.env`, custom local
configuration, or CritterWatch license file was copied or read.

Before launch, ports `18080–18087` and `15888` had no listeners; Podman had no
containers or volumes. The documented Podman environment was used with the
normal launch profile:

```sh
export PATH="/opt/podman/bin:$PATH"
export ASPIRE_CONTAINER_RUNTIME=podman
dotnet build CoreBanking.slnx
dotnet run --project src/CoreBanking.AppHost
```

The build succeeded with **68 NU1507 warnings and zero errors**. The warnings
are NuGet package-source-mapping warnings for the configured multiple sources;
they did not prevent restore or build. The AppHost started at
`2026-11-02T16:35:23-05:00` from the clone directory. Its launched PID was
`39575`; the verified AppHost child was PID `39585`. The resource processes'
working directories were under the clone. All initial readiness probes
returned HTTP 200 within **11.4 seconds**.

| Probe | Result |
|---|---:|
| Keycloak discovery — `demobank` | 200 |
| Keycloak discovery — `harborcu` | 200 |
| Accounts `/health` | 200 |
| Finance `/health` | 200 |
| Party `/health` | 200 |
| Products `/health` | 200 |
| Accruals `/health` | 200 |
| CritterWatch root | 200 |
| Aspire dashboard root | 200 |

The dashboard root redirected the browser to its login page. No dashboard
access-token URL was opened or captured; the HTTP 200 probe does not claim an
authenticated Aspire dashboard visual.

## Direct first-account walkthrough

Requests went directly to the documented local service endpoints, using
disposable realm fixtures and in-memory tokens. No credentials, token values,
Authorization headers, or response bodies containing credentials were printed
or persisted. Synthetic run ID: `e12-freshclone-20261102-1633-5e4ecda`;
business date: `2026-10-20`.

| Gate | Observed result |
|---|---|
| Party registration and onboarding | Registration HTTP 201; onboarding HTTP 200, `Eligible` / `SYNTHETIC_APPROVED`, update position 4. |
| Product | Draft HTTP 201; version 1 defined once with USD, 2.5% annual rate, `Actual365`, `ToEven`, zero monthly fee; publication HTTP 200; catalog returned the matching published terms. |
| Account opening | Teller POST HTTP 201; account `c4d30c2f-2329-54e2-8b31-14eafbba433c`. |
| Balance projection | HTTP 200 within three bounded reads; USD/Open, current and available balance `125.50`, held amount `0`, stream version `1`, projection position `1`. |
| Finance journal | HTTP 200; account/journal IDs matched; `synthetic-cash` `+125.50`, `deposit-liability` `-125.50`; net zero. |
| Finance trial balance | Auditor read returned current state at projection position `1`, target position `1`; the same two lines balanced to zero. |
| Same-key replays | Party, product, and account replays returned the same IDs. Product remained at one version; account stream version remained `1`; Finance journal stayed at two balanced lines; trial balance stayed current. |
| Second bank readiness | `harborcu` teller Accounts ping, ops Products catalog, and auditor Finance trial-balance reads all returned HTTP 200 with the expected tenant. |

The completed response-gated sequence made **24 business HTTP requests**, used
six in-memory token exchanges, and passed **22/22 assertions**. The
projection/journal reads used bounded polling; no fixed-delay success was
assumed.

The first probe attempt exposed an assertion mistake in the smoke helper, not an
application failure: it looked for catalog currency at the top level, while the
actual response nests it under `terms`. Ten bounded, read-only catalog reads
did not match that incorrect predicate. The response schema was inspected
without exposing credentials, the predicate was corrected, and the same run
keys were resumed. The already-defined terms were verified rather than
redefined.

## CritterWatch observations and limits

The CritterWatch Services page was connected and showed **four of five
services Healthy; Finance Critical**. The read-only Timeline showed one active
exception-threshold alert. Dead Letters showed one Finance dead letter on
`finance.account-transactions`, type `RejectedBankEnvelope`, exception type
`RejectedBankTenantException`. The quarantined envelope was not opened, replayed,
or discarded, and the cause was not inferred from its metadata. All application
health endpoints remained HTTP 200.

In the Finance/demobank Event Store Explorer, CritterWatch displayed a main
store high-water mark of `1`, two idle projections, no reported projection
activity, and zero projection dead letters. This does not agree with the direct
Finance API, which returned the current trial balance at position `1`. The
store/projection UI mapping remains unresolved; the direct API response and
replay invariants are the evidence for the business result. This smoke does not
claim that CritterWatch is all-green or that the telemetry discrepancy is fixed.

Visual screenshots are retained as session artifacts, not checked-in binary
files:

- `fresh-clone-validation-report.html` and
  `screenshots/01-fresh-clone-validation-report.png` — sanitized validation
  summary; explicitly labeled as a report, not application UI.
- `screenshots/02-critterwatch-services.png` — connected services and the
  observed Finance alert.
- `screenshots/03-critterwatch-finance-projections.png` — selected
  Finance/demobank store and projection status as displayed by CritterWatch.

## Cleanup

After screenshots and walkthrough completion, SIGINT to the verified AppHost
PID stopped the cloned AppHost and its launched service processes. Podman
reported no remaining containers, and ports `18080–18087` and `15888` were
clear. No unrelated process, container, volume, or shared data was stopped,
removed, reset, or purged. The local clone and validation artifacts were kept
for inspection.
