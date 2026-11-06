# 06 — Prepared October 2026 history

This is **synthetic prepared historical demo data**, not the result of today's
onboarding or EOD button. Newly onboarded accounts remain separate. The runner
uses public service HTTP, actual RabbitMQ delivery and the services' normal
handlers/projections. It never connects to a context database, injects Finance
events, changes the clock, or reissues a statement.

## Supported Aspire invocation

Requires the normal [README prerequisites](../../README.md#prerequisites-and-run)
and Python **3.9+ on macOS/Linux** (standard library only). October must be
completed: run on or after **November 1, 2026, New York business time**.
Do not run competing AppHosts or use an already-used bank for a fresh fixture.

```sh
dotnet run --project src/CoreBanking.AppHost -- --PortalHistory:Enabled=true
```

In Development this adds the `portal-history` executable, waits for Party,
Products, Accounts, Accruals, Finance and Keycloak health/readiness, and holds
the portal behind `WaitForCompletion(portal-history)`. Only after both banks'
statement artifacts and lists resolve does the runner exit successfully and
the portal start. The option is opt-in so existing empty-bank scenarios remain
available. Enabling it in Production/Staging throws before resource startup.
The runner independently verifies Development through both services' guarded
preflight routes; a command-line environment value is not sufficient.

The runner uses the existing local password-grant `core-banking-api` client and
the provisioned teller1/ops1 and teller2/ops2 identities. It reads their disposable
realm-import configuration in memory. It never reads `.env`, prints HTTP bodies,
exports credentials, persists tokens, or changes the authentication model.
Keycloak tokens are refreshed in memory when their local lifetime expires.
Keep this topology local-only, as with the rest of the demo.

## Fixture and observations

Namespace: **`portal-history-v1`**, with the bank in every fixture command key.
Each bank gets a separate synthetic Jamie Doe Party/profile/locality, a Checking
product with code `HISTORY-V1`, version 1 effective October 1, 5% Actual365
interest, ToEven rounding, and no fees. Demo Bank uses USD; HarborCU uses CAD.

| Business date | Activity |
|---|---|
| October 1 | Open historical account with 500.00; accrue 0.07 |
| October 2 | Deposit 100.00; accrue 0.08 |
| October 3 | Withdraw 25.00; accrue 0.08 |
| October 4–31 | Each day's accrual, 0.08 per day |
| October 31 | Capitalize 2.47, close October, issue statement revision 1 |

Movements are deliberately interleaved with daily runs. Accounts prohibits
backdated accruals after later-dated monetary activity; funding October 2/3
before the October 1 accrual would make that immutable batch unpostable.

The October statement has **opening balance 0.00**, since the account itself
opens on October 1; the 500.00 opening funding is an in-period line, not a
pre-period opening balance. Closing balance is **577.47**, with 34 Finance
deposit-liability lines. Accounts has 35 transactions: opening, deposit,
withdrawal, 31 accruals and capitalization. Finance recognizes the interest
through daily journals; capitalization has completion receipts, **not a second
interest-credit journal**.

For every date, the runner confirms the finite expected Accounts source IDs
through Accruals `input-status`, including the exact opening balance and full
immutable terms snapshot, date, product/version and currency, before dispatch.
If opening delivery is delayed, the runner waits for that evidence; a mismatch
refuses before the first daily batch can lock the date. It observes the exact daily accrual source in
Accounts, the Finance daily completion evidence and its balanced journal before
advancing. All 31 posted accrual source IDs must also reach Accruals before
capitalization. Close uses the **returned capitalization period ID**, not a
fixture-generated close ID. Capitalization posting, Finance readiness, fresh
balanced trial balance, closed-period read, and fresh artifact/list are mandatory.
The artifact's exact source set, revision count, range and balance arithmetic are
checked. Timeouts are unresolved, never successful readiness.

## Resume and refusal

Aspire allocates a unique, non-secret state file under
`artifacts/portal-history-v1/` for each disposable topology lifetime. Find the
exact path in the `portal-history` executable arguments in the Aspire dashboard.
It contains immutable request intents, accepted IDs and observation markers,
not authentication. Keep it until that topology is discarded.

If the executable exits unresolved, inspect the reported stage without making
interactive writes. Rerun/restart that **same executable with its unchanged
arguments**, so the portal completion gate can observe a successful exit.
For manual preparation against a running Development topology, before using
the portal, the equivalent command is:

```sh
python3 scripts/demo/portal_history.py --environment Development \
  --state artifacts/portal-history-v1/manual.json --timeout-seconds 120
```

For a retry, replace `manual.json` with the **original** state path; never
allocate a new path/key after an unknown POST result. A manually invoked runner
does not release an already-failed Aspire executable's completion gate: restart
that executable under Aspire with its original arguments afterward.

State writes use atomic replacement, file/directory fsync and private permissions.
An intent is persisted **before** dispatch, and returned IDs immediately after
acceptance. A process lock prevents two users of the same state file. On resume,
known product/detail, account transactions, locks, close and statement facts are
read first; accepted resources are retained. The non-idempotent product-version
definition is reconciled by its authoritative detail read, never blindly retried.
Unknown outcomes use only the original command, body and key. Automatic in-run
POST retry is limited to the two known pre-execution Accounts eligibility
propagation rejections. Observation polling has a bounded timeout (1–600 seconds
per barrier); its cadence is not a readiness condition.

Before **any** write, both banks must pass preflight. Existing foreign historical
accounts, empty or incompatible date locks, incompatible fixture products,
overlapping closes, unexpected statement revisions, incomplete chronological
history, or truncated evidence refuse with an actionable diagnostic. The fixed,
read-only `/api/dev/tenants/{tenant}/portal-history/preflight` routes belong to
Accruals and Finance, require ops, enforce the claim tenant, and are not mapped
outside Development. They are not forwarded through the BFF.

The runner assumes exclusive preparation of these disposable banks. These
finite source barriers are not global quiescence or a distributed transaction
with concurrent staff writes. Seed **before** the interactive workflow.
Never delete one locked batch, replace its key, edit an issued artifact, or use
a new namespace to evade an existing date lock. For incompatible used tenants,
explicitly discard the **owned disposable demo topology** using the normal
reset workflow and start fresh. Never stop/reset another user's stack.
A changed fixture definition requires a reviewed **new namespace**; the stored
definition digest refuses silently altered economics/profile/range. A state
file belongs to its original database lifetime; do not reuse it after those
databases are destroyed.

## Verification

```sh
python3 -m unittest discover -s scripts/demo -p test_portal_history.py -q
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore \
  --filter 'FullyQualifiedName~HistoricalFixturePreflightTests|FullyQualifiedName~ProcessSlice7Tests|FullyQualifiedName~FinanceSlice5Tests' -v quiet
dotnet test tests/CoreBanking.Contracts.Tests/CoreBanking.Contracts.Tests.csproj --no-restore -v quiet
dotnet build CoreBanking.slnx --no-restore -v quiet
```

The Python contract fake drives the **same runner** and models public HTTP
responses, not Finance database shortcuts. It tests a fresh two-bank run,
same-state rerun, crash/resume at every write-intent/accepted-response/saved-ID
and observation checkpoint, delayed replication/Finance barriers, conflicting
locks/closes, immutable command/definition checks, future/Production/Staging
refusal and authentication-free state. Actual service tests cover tenant/ops
authorization and unmapped non-Development routes. Those fakes do not replace
the real Aspire/broker validation; runtime evidence is recorded below after
execution. Opening-terms fixtures include the complete public snapshot
(`productId`, `productVersion`, and economics). `FinanceSlice5Tests` also reads
the actual serialized Accruals HTTP response and checks those camel-case fields
and economic values from the wire.

### Earlier live validation — November 6, 2026

The evidence below predates the opening-terms contract correction described in
the revalidation record. It demonstrates the earlier topology run only; it is
not acceptance evidence for the corrected runner.

The implementation was exercised on an **owned fresh Aspire topology**,
using the normal imported local realm identities, all five service HTTP
interfaces and RabbitMQ. No Finance/Accounts events or documents were inserted
by the runner or validation driver. Existing shared listeners/containers were
checked before starting; only the owned topology was stopped afterward.

Executed startup:

```sh
ASPIRE_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS=true \
  dotnet run --no-build --project src/CoreBanking.AppHost -- \
  --PortalHistory:Enabled=true >/dev/null 2>&1
```

The dashboard-only environment flag/output suppression was used for this owned
local validation to avoid capturing dashboard login tokens; neither is needed
for the supported interactive invocation above.

Aspire's executable accepted **82 commands** across both banks. Its success
marker was observed before the gated portal returned `/health` **200**.
The same runner was then invoked against the same topology/state and re-read
the public artifacts. Accounts transaction responses and complete statement
revision payloads were identical before/after rerun.

| Public evidence | Demo Bank | HarborCU |
|---|---:|---:|
| Currency | USD | CAD |
| Daily batches / date locks | 31 / 32 | 31 / 32 |
| Accounts transactions | 35 | 35 |
| October closed periods | 1 | 1 |
| Fresh statement revision / lines | 1 / 34 | 1 / 34 |
| Opening / closing balance | 0.00 / 577.47 | 0.00 / 577.47 |
| Exact rerun changed financial facts | No | No |

Non-secret local evidence is in
`artifacts/portal-history-v1/live-evidence.json`; the completed disposable
topology's state is retained alongside it. Do not reuse that state for a
different database lifetime.

Additional executed commands:

```sh
python3 -m unittest discover -s scripts/demo -p test_portal_history.py -q
# 22 passed, including 705 restored interruption checkpoints

dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore \
  --filter 'FullyQualifiedName~HistoricalFixturePreflightTests|FullyQualifiedName~ProcessSlice7Tests|FullyQualifiedName~FinanceSlice5Tests|FullyQualifiedName~FinanceSlice5BalanceTests' -v quiet
# 79 passed, 0 failed, 0 skipped

dotnet test tests/CoreBanking.Contracts.Tests/CoreBanking.Contracts.Tests.csproj --no-restore -v quiet
# 67 passed, 0 failed, 0 skipped

dotnet build CoreBanking.slnx --no-restore -v quiet
# 20 existing warnings; 0 errors
```

Actual AppHost activation with `DOTNET_ENVIRONMENT=Production`,
`ASPNETCORE_ENVIRONMENT=Production`, `--no-launch-profile` and
`--PortalHistory:Enabled=true` was separately rejected with
`PortalHistory is Development-only` before resource startup.

The exhaustive durable-state simulation restores both independently committed
remote facts and the on-disk state bytes at **705 interruption checkpoints**:
82 intents, 82 accepted commands, 82 saved responses and 459 observation points.
It restarts the runner from those bytes without retaining unsaved Python state.
The expanded test suite also blocks each of all 31 dates, tests an accepted
deposit followed by a lost HTTP response, chunks 101 sources into 100+1, refuses
wrong locked bases/revisions, and prevents close while Finance is stale.
Delayed opening replication with matching opening balance/terms proceeds; a
wrong delayed balance or terms snapshot refuses before any daily date is locked.

**Validation boundary:** exhaustive interruption testing uses contract fakes and
real state files, with fsync mocked for test speed; the real Aspire run proves
the full two-bank HTTP/broker/readiness path and exact rerun, not 705 separate
OS/process-kill experiments. Power-loss/filesystem-fault testing and concurrent
interactive writers are not claimed. Windows is not a supported invocation in
this slice (the local process lock uses POSIX `fcntl`).

### Revalidation after opening-terms contract correction — November 6, 2026

The runner now compares the complete `AccountProductTermsSnapshotV1` payload,
including its nested product identity/version, while the product-create request
continues to use the product API's economic-terms payload.

The Python suite passed with 24 tests. The focused .NET Alba test
`AccrualInputEndpointReturnsOnlyRequestedDatedInputsWithTenantIsolation`
passed and now asserts the real serialized response's top-level and nested
product identities, version, effective date, currency, rate, fee rules,
day-count and rounding fields. `dotnet build CoreBanking.slnx --no-restore
-v quiet` completed successfully.

Before starting Aspire, `aspire ps` reported no active app; the runner's fixed
service ports (18080–18088) and standard PostgreSQL/RabbitMQ ports had no
listeners. The owned Development AppHost then started; Accounts, Finance,
Party, Products, Accruals and Portal `/health` endpoints returned 200, and
both local realm discovery endpoints returned 200.

The corrected live Accruals HTTP response returned 200 with
`openingObserved=true`; both top-level product identity fields matched the
fixture, and the nested terms exactly matched all eight expected fields,
including `productId` and `productVersion`. This verifies the specific
opening-terms comparison against the real serialized service response.

Read-only public service reads after the attempt also confirmed the existing
historical facts in both tenants:

| Public evidence | Demo Bank | HarborCU |
|---|---:|---:|
| Daily batches / date locks | 31 / 32 | 31 / 32 |
| Capitalization requests / closed periods | 1 / 1 | 1 / 1 |
| Account transactions / unique source IDs | 35 / 35 | 35 / 35 |
| Fresh statement revision / lines | 1 / 34 | 1 / 34 |
| Unique statement line source IDs | 34 | 34 |
| Opening / closing balance | 0.00 / 577.47 USD | 0.00 / 577.47 CAD |

That specific run did not establish live seed acceptance. Running
`python3 scripts/demo/portal_history.py --environment Development --state
artifacts/portal-history-v1/2ef816dc830249748d65822004ec3abd.json
--timeout-seconds 120` stopped at
`demobank/deposit-transaction: unresolved after bounded polling`. The public
Accounts transaction read returned 200 with 35 transactions, but the saved
deposit receipt in that state was not present in the returned rows. The
persisted fixture state and currently running database therefore do not
reconcile. The runner marked the state incomplete; no further seed/retry, new
namespace, reset, or cleanup was attempted because that could duplicate facts
or destroy another runtime's data. The old `live-evidence.json` record above
does not establish post-fix full-seed acceptance. The old state remains
incomplete and was not reused. The later clean-topology acceptance is recorded
below; it does not repair or overwrite the failed attempt's state.

### Fresh exclusive-topology acceptance — November 6, 2026

The corrected fixture passed end-to-end on a new, exclusively owned Aspire
topology. Before startup, `aspire ps` reported no AppHost, `podman ps -a` showed
no containers, `podman volume ls` showed no volumes, and the fixed service,
dashboard, PostgreSQL and RabbitMQ ports were unoccupied. This exclusive clean
start was used rather than concurrent `aspire run --isolated`: the current
runner and imported Keycloak realms intentionally address their stable local
HTTP ports. No pre-existing stack or saved runner state was changed; the
fixture namespace and economics were unchanged.

Standalone fresh-run invocation (from the repository root; first verify the
AppHost, container, volume and fixed-port ownership checks above):

```sh
ASPIRE_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS=true \
  aspire run --non-interactive --apphost src/CoreBanking.AppHost -- \
  --PortalHistory:Enabled=true >/dev/null 2>&1
```

Aspire generated new infrastructure containers with random names and host
ports; the app used the stable local HTTP service ports. Keycloak discovery and
Accounts, Finance, Party, Products, Accruals and the gated Portal health checks
returned HTTP 200. The runner's new, topology-specific state file was
`artifacts/portal-history-v1/fbf3271b4246461b8ca4f3a3de4477bc.json`.
It completed **82/82 accepted commands** and recorded **283 observations**;
each bank recorded 31 dated-input barriers, 31 posted daily accruals, 31 Finance
completion barriers, and 31 balanced daily-journal observations. The October 31
finite-source barrier observed all 34 expected sources, reported no missing
sources, and confirmed the opening balance/terms evidence before capitalization.
The new Podman containers were `postgres-nmfzhhct`, `rabbitmq-qfdnkauk` and
`keycloak-eagmreya`; Aspire assigned fresh host ports rather than reusing any
pre-existing container or volume.

The same runner was then invoked against the same running topology and state:

```sh
python3 scripts/demo/portal_history.py --environment Development \
  --state artifacts/portal-history-v1/fbf3271b4246461b8ca4f3a3de4477bc.json \
  --timeout-seconds 120
```

It exited successfully. Public HTTP snapshots before and after that rerun show,
for both Demo Bank and HarborCU: 35 Accounts transactions with 35 unique source
IDs (1 opening, 1 deposit, 1 withdrawal, 31 daily accruals and 1 capitalization);
the October period closed; one fresh statement at revision 1 with 34 lines; and
opening/closing balances of **0.00/577.47 USD** and **0.00/577.47 CAD**
respectively. Each final finite-source response observed 34/34 sources with
zero missing IDs. The full public response bodies, state hashes and sanitized
counts are retained at
`artifacts/portal-history-v1/live-evidence-isolated-fbf3271b4246461b8ca4f3a3de4477bc.json`;
no tokens or credentials are included.

The rerun left the runner-state bytes and every stable public response/fact
identical. Raw snapshots differ only in read-time metadata (`checkedAt` and
`projectionProgressUpdateAgeSeconds`), which naturally refreshes on reads; the
evidence preserves both actual responses and identifies these fields.

Validation on the same checkout:

```sh
python3 -m unittest discover -s scripts/demo -p test_portal_history.py -q
# 24 passed

dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore \
  --filter 'FullyQualifiedName~HistoricalFixturePreflightTests|FullyQualifiedName~ProcessSlice7Tests|FullyQualifiedName~FinanceSlice5Tests|FullyQualifiedName~FinanceSlice5BalanceTests|FullyQualifiedName~AccrualInputEndpointReturnsOnlyRequestedDatedInputsWithTenantIsolation' -v quiet
# 79 passed, 0 failed, 0 skipped
```

After acceptance, only this owned AppHost was stopped using
`aspire stop --apphost src/CoreBanking.AppHost` (without `--force` or
`--volumes`). `aspire ps`, `podman ps -a` and the fixed-port check then showed no
running app, containers or listeners. The initial volume list was empty; the
normal stop removed only the database resources created by this AppHost, and
there were no pre-existing volumes or other AppHosts to stop, delete or reset.
