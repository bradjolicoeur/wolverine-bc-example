# E14: Controlled Finance retry and recovery demonstration

**Date:** 2026-11-03

**Runtime:** repository-owned Aspire `http` launch profile; Development-only
synthetic EOD fault; CritterWatch 1.1.1, Wolverine 6.56.0, Marten 9.57.0

**Scope:** one transient Finance EOD exception, automatic Wolverine recovery,
recorded-time balance, one daily accrual and exact stable-key replay. No
banking UI, licensed operator action, quarantine replay/discard, or queue purge.

## Outcome

The same accepted Finance EOD job returned **404** while the one-shot fault was
pending and **200** after Wolverine's normal retry. CritterWatch Durability
showed the Finance `demobank` database's Inbox increase from **0 to 1**, with
Dead Letters staying at **0** and health remaining Healthy; after recovery,
Inbox returned to **0**, Handled advanced from **2 to 3**, and Dead Letters
remained **0**.

The first attempt proved a controlled pending-work window and automatic
recovery, but did **not** close the implementation-plan visible-failure gate. CritterWatch
showed an aggregate inbox count, not the failed envelope, retry count, or
per-envelope retry/error status. Its Messaging Explorer did not populate the
Finance `EndOfDayRunRequested` exception metric in this run. The pending
screenshot is not a failure/DLQ screenshot, and the dashboard did not expose
the Wolverine envelope ID. The exact operation/job ID and one-shot fault
counter correlate the application observation, but not a dashboard envelope
row. The bounded continuation below subsequently captured a genuine **Error**
hop with `DevelopmentDemoFaultException` and an **Ok** recovery hop for the
same envelope through CritterWatch's supported keyless conversation API.
This is actual failure/recovery evidence, not an inbox inference or a DLQ.
It is historical hop detail displayed after recovery, not a screenshot of
a live pre-recovery error badge in the native console.

## Reproducible presenter flow

Start exactly one repository-owned AppHost with the normal `http` profile,
Podman, and the opt-in fault configuration:

```sh
PATH=/opt/podman/bin:$PATH ASPIRE_CONTAINER_RUNTIME=podman \
  DemoFaults__Enabled=true \
  DemoFaults__FirstRetryDelayMilliseconds=30000 \
  dotnet run --project src/CoreBanking.AppHost
```

Wait for Keycloak discovery and every service `/health` endpoint to return
**200**. Complete the recorded-time balance and one synthetic USD 1.00 deposit
steps in [`03-as-of-and-recovery.http`](../../scripts/demo/03-as-of-and-recovery.http),
then:

1. Read the Development fault state; require Enabled, unarmed, and the expected
   initial count. Arm once and verify it is armed.
2. Send one `POST /api/ops/eod` for `demobank`; record its `jobId`. Verify the
   one-shot counter advances exactly once and the switch is no longer armed.
3. Before the 30-second cooldown ends, inspect CritterWatch Durability for the
   `finance-demobank` database. Compare Inbox to baseline and confirm Dead
   Letters did not increase. In this run the row was Healthy, Inbox **1**, Dead
   Letters **0**. Treat this as aggregate pending inbox depth only. Do not
   claim the UI identified a retrying envelope, and do not interact with any
   dead letter.
4. Read the same EOD job. It returned **404** during the pending window, then
   **200** with the same `jobId` after automatic recovery. Do not resend the
   EOD POST or use a CritterWatch operator action.
5. Submit the exact daily accrual key once and wait for the account transaction,
   Finance journal, and current trial balance. Only after these completion
   checks, submit that exact key once more; a **202** is acceptance, not proof
   of completion. Re-read all results and compare source ID, journal lines,
   and projection positions.

The walkthrough markdown documents the request gates, bounded reads, and
limitations. Never use “Send All”; do not arm an already armed switch or change
a key to force another attempt.

## Observed synthetic operation and results

All identifiers and amounts below are generated demo data.

### Recorded-time account flow

| Observation | Result |
|---|---|
| Account | `2366c432-8ea1-577f-8f64-87a94c6d1a7d` |
| Product | `8bb47dc5-534f-7cfd-b700-b17abb5869d0` |
| Opening transaction | Source event `2366c432-8ea1-577f-8f64-87a94c6d1a7d`; USD 125.50 |
| Deposit | Source event `1417ab8e-e570-4b22-aae0-26f7922d9af0`; USD 1.00 |
| Recorded-time boundary | Balance remained USD 125.50 at event watermark 1 after the later deposit |
| Current account projection after deposit | USD 126.50, projection position 2 |

### EOD retry and recovery

- The one-shot Development Finance fault was armed and consumed once:
  `Armed=false`, `InjectedCount` advanced by one.
- One `POST /api/ops/eod` returned **202** with job ID
  `31c8c10c-0d2f-416c-83bc-e21256a5c6a1`.
- The same job GET returned **404** while pending and **200** after recovery.
  The request was not replayed.
- CritterWatch before/pending/recovered screenshots are listed below.
  Messaging Explorer showed the Finance EOD row but its exception-rate metric
  was blank. Durability showed a pending inbox delta and zero dead letters,
  not a message-level failure status.

### Daily accrual, journal, replay, and tenant isolation

- Business date: `2026-11-04`; timezone: `America/New_York`; calculation
  version: `1`.
- Stable root key: `demobank:2026-11-04:Daily:calc-v1`.
- Exact account operation key:
  `demobank:2026-11-04:Daily:calc-v1:product-8bb47dc5-534f-7cfd-b700-b17abb5869d0:v1:currency-USD:account-2366c432-8ea1-577f-8f64-87a94c6d1a7d:interest`.
- The operation-specific account key resolved to exactly one transaction:
  source event `fa71ee5e-7920-5f27-96fc-51db86d9488a`, amount **USD 0.01**.
- The account transaction projection reported **StreamVersion 3** and
  **ProjectionPosition 3**. Its exact transaction list contained opening
  USD 125.50, deposit USD 1.00, and the one interest transaction USD 0.01.
  This is historical evidence from before opening appended a separate display
  reference event. In a fresh run today those same account facts produce
  stream version 4; the reference assignment advances projection metadata but
  adds no transaction or monetary movement.
- Read-only Finance journal lookups returned **200** for all three
  operation-linked IDs: account ID (opening), deposit source ID, and interest
  source ID. Each journal had two balanced lines:

  | Journal source | Debit/positive line | Credit/negative line | Net |
  |---|---|---|---:|
  | Opening | `synthetic-cash` +125.50 | `deposit-liability` -125.50 | 0.00 |
  | Deposit | `synthetic-cash` +1.00 | `deposit-liability` -1.00 | 0.00 |
  | Accrual | `interest-expense` +0.01 | `deposit-liability` -0.01 | 0.00 |

- DemoBank Finance trial balance was current at projection/event/target positions
  **4/4/4**. Its exact USD balances were `synthetic-cash` **126.50**,
  `deposit-liability` **-126.51**, and `interest-expense` **0.01**; net **0.00**.
  The event-store value is a sequence position, not a count of journal
  postings. The three operation-linked journals above were each individually
  fetched and balanced.
- HarborCU's own authorized trial-balance read remained at event/projection/
  target positions **0/0/0**. No HarborCU event advance was observed.
- Replaying the exact daily key returned **202** with the same key. Subsequent
  reads still returned exactly one matching account transaction with the same
  source event ID, unchanged journal lines, and a current trial balance at
  position **4**. Thus the 202 was followed by read-side completion evidence;
  it was not treated as completion by itself.

The first attempt's banking APIs returned no Wolverine envelope ID, and
CritterWatch's aggregate Durability row did not expose one. The continuation
below found it in supported conversation hop detail. No full envelope, raw log, connection
string, credential, token, or secret is included here.

## Screenshots and recording

The PNGs were reviewed for credentials, JWTs, authorization values, connection
strings, and full envelopes; none were visible.

- [`e14-critterwatch-before.png`](e14-critterwatch-before.png) — Messaging
  Explorer before the controlled EOD request; its Finance exception metric was
  not populated.
- [`e14-critterwatch-pending.png`](e14-critterwatch-pending.png) — Finance
  Durability during the retry cooldown: aggregate Inbox 1, Dead Letters 0.
  This is a pending-state screenshot, not a visible error/retry-status image.
- [`e14-critterwatch-recovered.png`](e14-critterwatch-recovered.png) — Finance
  Durability after recovery: Inbox 0, Handled 3, Dead Letters 0.

No recording was made; the available browser workflow did not provide a safe
recording mechanism for the authenticated page.

## Validation and cleanup

- Solution build: `dotnet build CoreBanking.slnx --no-restore --verbosity quiet`
  — **passed** (exit 0; existing NU1507 source-mapping warnings).
- Targeted tests: `dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj
  --no-restore --filter
  'FullyQualifiedName~DevelopmentFaultSwitchTests|FullyQualifiedName~DevelopmentFaultRouteTests|FullyQualifiedName~AccrualBatchTests'`
  — **14 passed, 0 failed, 0 skipped**. This is targeted evidence for the
  Development-only delay and existing fault/accrual behavior, not a rerun of
  the prior full 369-test suite.
- The only demo runtime was the repository AppHost. Its listener owner was
  DCP PID 39887 with working directory under `src/CoreBanking.AppHost`; its
  AppHost process was PID 39874. After sending SIGINT to that owned AppHost,
  ports **18080–18087** and **15888** had no listeners.
- The AppHost/DCP normal shutdown removed its session containers. No manual
  database reset, queue purge, `podman volume rm`, or prune command was run;
  after shutdown `podman ps -a` and `podman volume ls` listed no resources.
  No CritterWatch replay/discard action was used. Because the AppHost resources
  were ephemeral, this run's container-backed state is no longer available.

## CritterWatch observation and limitations

### One bounded continuation

The second attempt used the same normal launch profile with
`DemoFaults__FirstRetryDelayMilliseconds=60000`. All six service health routes
and DemoBank Keycloak discovery returned 200 before use. Exactly one EOD POST
and one armed fault were used; no banking mutations or repeated faults were
needed. The fault count was 1 throughout and the switch remained unarmed.

| Exact correlation | Synthetic identifier |
|---|---|
| EOD job/stream | `66da8d3e-728a-48e8-a018-093e9d82b835` |
| Correlation/conversation | `15754457073b5b7669946e5ceb4b468e` |
| Wolverine envelope/message | `08df39e6-0e5b-cbae-cecf-5fe5c6c00000` |
| Persisted EOD event | `7837c6ba-1dfa-486c-a058-4087e4f8f6ed` |

The same job GET returned 404 at 0, 10, 20, 30, 40 and 50 elapsed seconds;
it returned 200 with the same job ID at 60 seconds and every read through
120 seconds. The read-only conversation response subsequently contained:

- **Error**, `DevelopmentDemoFaultException`, Finance `EndOfDayRunHandler`,
  envelope `08df39e6-0e5b-cbae-cecf-5fe5c6c00000`, start
  `2026-11-03T20:07:15.636182Z`, duration **60,115.07 ms**.
- **Ok**, the same handler and exact envelope ID, start
  `2026-11-03T20:08:15.715028Z`, duration **36.212 ms**.

Targeted read-only PostgreSQL queries selected IDs, correlation, type, version
and sequence only, never event bodies or envelope bodies. They established
one `end_of_day_run_started` event at version/sequence 1 for the exact job
stream and the same conversation correlation. The exact envelope row was
`Handled`; its `attempts` field was 0, so that field is **not** claimed as a
retry counter. Finance DemoBank dead-letter count was 0.

The supported keyless reads used were:

```text
GET /api/critterwatch/conversations/recent
GET /api/critterwatch/conversations/15754457073b5b7669946e5ceb4b468e
GET /api/critterwatch/services
GET /api/critterwatch/timeline
GET /api/critterwatch/system-health
GET /api/critterwatch/ingest-health
```

The [error/recovery screenshot](e14-critterwatch-error-recovery-api.png)
shows the actual conversation API response in the browser. Only JSON
indentation and font/wrapping were changed for legibility; no response values
were added or altered. It contains safe synthetic identifiers, span metadata
and the exception type, not full envelopes, passwords or authorization.
The [safe correlation extract](e14-cycle2-correlation.json) preserves the
operation-specific proof for reuse.

### Cadence, blank metrics, and native UI limitations

During 120 seconds of 10-second reads, the EOD handler `metrics` collection
remained empty. This was not explained by a 30-second window alone:
`lastTelemetryAppliedAt` advanced repeatedly (20:07:25, 20:07:41, 20:07:57,
20:08:13, 20:08:29, 20:08:45 and 20:09:01 UTC). System/ingest health returned
`healthy`. Finance Timeline contained only informational registration,
capability, node, leadership and agent-start events, not this handler error.
HTTP success/404 status is not evidence of the asynchronous handler exception.

Inspection of the installed assemblies' public defaults found metric
`SamplingPeriod` **5 seconds**, CritterWatch `PublishInterval` **2 seconds**,
governor ceiling **60 seconds**, full snapshot **2 minutes**, and telemetry
accounting-log interval **5 minutes**. The accounting interval is not a
per-handler flush interval. A fresh Wolverine options object defaults to
`SystemDiagnosticsMeter`; the default monitoring registration selected
`Hybrid` in the isolated inspection. No runtime metric-mode override was
made. This investigation does **not** establish the internal reason why
Finance's per-handler metrics stayed empty; it establishes that telemetry
was being applied and a simple short observation window is insufficient
to explain it. No telemetry/security policy was changed to manufacture a
nonzero exception metric.

Conversation detail supplied the missing actual exception evidence. Its
failed span lasted through the cooldown; the completed Error hop therefore
became observable after recovery, not at fault-injection time. The native
Conversations **When** view compacted this to one `handled` message with a
retry glyph; summary `hasFailure=false` despite an Error hop in the detail.
Always inspect individual `hops[].status` and `statusDescription`; neither
the summary flag nor the compacted handled label erases the historical
exception. The precise API response is the presenter failure/recovery view.
No claim is made that the native timeline or Messaging Explorer displayed
a live error badge before recovery.

The visible-failure evidence is now supported **through this keyless
CritterWatch API view**, not the original pending screenshot. A stricter
requirement for a native, live pre-recovery UI error badge remains unverified.

### Final validation and cleanup

The exact rerun command and completed **14 passed / 0 failed / 0 skipped /
14 total** counters are retained in
[`e14-targeted-tests.txt`](e14-targeted-tests.txt), not a raw runtime log.
The selector and flags are explicitly recorded there; it is not a full-suite
claim or a hidden-exclusion result.

The continuation AppHost PID 44077 and DCP PID 44090 were positively identified
under this repository; DCP's working directory was `src/CoreBanking.AppHost`.
SIGINT to that owned AppHost disposed its runtime and child process tree.
The targeted tests ran only after that runtime stopped. Final listener checks
covered every port 18080-18087 and 15888; no listeners remained. No manual
volume deletion, queue purge, quarantine replay/discard or paid operation
was performed. Pre-existing Squad changes remain untouched. The temporary
assembly-inspection project was removed. No commit or push was made.
