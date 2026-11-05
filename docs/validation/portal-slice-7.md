# Portal financial/process writes — spec 07 slice 7

## Wire contract and authorization

All routes use the current signed-in human's access token. The BFF has no service
credentials and does not read another context's database. `accruals-api` discovery,
its Aspire reference, the 15-second client timeout and disabled redirects already
existed in slice 6 and are retained.

| Browser route | Downstream route | Role / accepted evidence |
|---|---|---|
| POST `/bff/accounts/{accountId}/deposits` | Accounts POST `/api/accounts/{accountId}/deposits` | teller; existing `transactionId` |
| POST `/bff/accounts/{accountId}/withdrawals` | Accounts POST `/api/accounts/{accountId}/withdrawals` | teller; existing `transactionId` |
| POST `/bff/ops/eod` | Finance POST `/api/ops/eod` | ops; `202 { jobId, tenantId, accepted: true }` |
| GET `/bff/ops/eod/{jobId}` | Finance GET `/api/ops/eod/{jobId}` | ops; identity/audit facts for a recorded start |
| POST `/bff/accruals/daily` | Accruals POST `/api/tenants/{sessionTenant}/accruals/daily` | ops; `202 { runKey, status: "queued" }` |
| POST `/bff/dev/accruals/month-end` | Accruals POST `/api/dev/tenants/{sessionTenant}/accruals/month-end` | ops, Development only; `202 { periodId, runKey, businessDate, status: "queued" }` |
| POST `/bff/finance/periods/close` | Finance POST `/api/finance/periods/close` | ops; `202 { periodId, status: "queued" }` |
| POST `/bff/finance/statements` | Finance POST `/api/finance/statements` | ops; `202 { statementId, status: "queued" }` |

No initial-issue correction/reissue BFF route or allowlist entry is added.
Auditor, teller, customer-service, customer, accounts-service and finance-jobs
cannot execute ops writes. The existing slice-6 statement, period/readiness and
Accruals input-status reads retain their independent role and query policies.

Browser JSON payloads:

- Deposit/withdrawal: `{ amount, currency, businessDate }`. Accounts continues
  to enforce amount precision/positivity, currency, lifecycle, holds and available
  funds. This does **not** prove concurrent available-funds safety.
- EOD: empty body or `{}`; optional non-empty GUID `correlationId`. The BFF
  supplies `tenantId`. EOD remains **only** accepted / start-recorded, not a
  daily accrual/capitalization/close pipeline.
- Daily: `{ businessDate }`, optionally the exact `timeZoneId`, `runKey`,
  `calculationVersion` and a non-empty GUID `correlationId`. The BFF supplies or
  validates `America/New_York`, `{sessionTenant}:{yyyy-MM-dd}:Daily:calc-v1`, and
  version 1. A foreign/arbitrary run key is rejected before forwarding.
- Month-end: `{ businessDate }`, optionally non-empty GUID `correlationId`.
  The date must be a calendar month-end no later than the current New York
  business date. The service preserves `PeriodCapitalizationIdentity.RootRunKey`
  and `PeriodCapitalizationIdentity.PeriodId(rootRunKey)`. Retain that exact
  `periodId` for close.
- Close: `{ periodId, periodStart, periodEnd, correlationId }`.
- Initial issue: `{ statementId, accountId, productId, productVersion,
  periodStart, periodEnd, correlationId }`.

Close/issue require non-empty semantic GUIDs and caller correlation, valid ranges,
and a positive product version where applicable. The BFF supplies session tenant
and contract version 1; it never substitutes random semantic IDs or overwrites
caller correlation with a request trace ID. Browser tenant/version/actor
overrides, unknown or duplicate JSON properties, wrong JSON types, null fields,
and all query overrides are rejected. Requests are bounded to 16 KiB.
Existing direct service contract defaults remain supported; direct service
unknown/duplicate fields and invalid versions are rejected.

Every browser write, including an empty EOD trigger and native logout, requires
session-bound CSRF. Binding now includes issuer, tenant, subject and a new
server-owned sign-in nonce, so a token from another bank or a later sign-in of
the same subject is invalid. Browser financial/process writes and the five
direct process admissions require **exactly one** `Idempotency-Key`, 1–128
printable non-space ASCII characters.

## Durable admission, not header-forwarding idempotency

`CoreBanking.Processes` supplies one shared admission implementation to Finance
and Accruals. The receipt identity hashes the tenant, issuer/subject, operation
and key as an unambiguous JSON tuple. A separate canonical typed-request digest
includes every semantic field, including caller body correlation. For omitted
correlation, daily/month-end use their deterministic run identities; EOD stores
its generated job identity once.

Admission opens an explicit tenant session at READ COMMITTED, starts a
transaction, acquires a database-local transaction-scoped advisory lock derived
from the full receipt identity, and **then** reads the receipt. This serializes
first insertions before any publication, including concurrent identical/different
bodies and a predecessor rollback. The full SHA-256 document identity, not the
64-bit lock identifier, decides identity/equality.

The winning request creates a `MartenOutbox` enrolled in that exact session,
publishes to the existing durable endpoint, inserts `ProcessAdmissionReceipt`,
and commits once. Failed receipt insertion rolls back command persistence too.
No dependency is resolved using Marten's disabled default tenant. A commit
followed by a lost HTTP response is recovered by a fresh session/host reading
the durable receipt.

Exact duplicates return the original **202 JSON** and accepted identifiers,
without another command publication or service-token acquisition. Different
canonical facts/correlation under the same scope/key return synchronous **409**.
Other tenants, authenticated subjects and operations have independent scopes.
Receipts have no TTL or expiration; retain them for the demo lifetime alongside
the admitted commands. Existing daily locks, capitalization identity, Finance
close/statement preconditions and Accounts transaction idempotency remain intact.

Month-end is absent at both application route tables outside Development.
The forwarding helper also checks the actual host environment, and the Accruals
handler independently returns 404 when directly invoked outside Development.
Flags, request bodies and session `capabilities.monthEnd` cannot authorize it.
The `/bff` fallback returns 404, never SPA HTML.

## Reconciliation and response handling

The BFF preserves downstream JSON/problem content types, status and body; it
does not retry POSTs or follow redirects. A transport interruption returns
502/504 with an explicitly unknown outcome, not completion/failure of the
business operation. Keep the reviewed body, key, tenant and semantic IDs.
An explicit same-body/same-key replay after reconciliation is safe.

Polling uses documented typed response IDs, not downstream `Location` headers:

- `jobId` → GET `/bff/ops/eod/{jobId}`. A missing job is unobserved; a successful
  read means its start was recorded, not “day closed”.
- `transactionId` → existing account transactions read and match that ID.
- Daily `runKey` → reconcile the existing finite-source Accruals input evidence
  and Finance period readiness; the current API has no terminal daily-job poll.
- Capitalization `periodId` → retain for close and the period readiness barrier.
- Close `periodId` → GET period/readiness; only persisted closed facts confirm close.
- Issue `statementId` → statement collection/artifact and its persisted revision.

No balances, pipeline completion or close/issue success are fabricated from 202.
No UI or seed changes were made.

## Validation

All database validation uses the existing isolated Finance fixture extended with
named ownership: an ephemeral `finance-slice5-{GUID}` PostgreSQL container, random
loopback port, tenant databases and unique schema, with only that container
stopped on disposal. Tests disable external Wolverine transports and realm
readiness services; they do not restart a live/shared Aspire host or touch shared
containers. Direct service tests observe committed outgoing/local durable
command inserts using fixture-owned transactionally written audit triggers.
The integrated BFF test loses the HTTP response **after** service admission,
then recreates the BFF session and service host against the same owned database.
Authentication/service identity are synthetic test seams, not a live Keycloak
or broker acceptance claim.

Final commands/results (all test selectors report zero failed/skipped):

```bash
dotnet build CoreBanking.slnx --no-restore --nologo -v:q
# succeeded: 0 errors, 29 warnings

dotnet test tests/CoreBanking.Portal.Tests --no-build --no-restore --nologo \
  --logger 'console;verbosity=normal'
# 66 passed

dotnet test tests/CoreBanking.Tests --no-build --no-restore --nologo \
  --filter 'FullyQualifiedName~ProcessSlice7Tests|FullyQualifiedName~BffProcessSlice7Tests|FullyQualifiedName~AccountWritesSlice7Tests|FullyQualifiedName~FinanceSlice5|FullyQualifiedName~AccrualDomainInvariantTests|FullyQualifiedName~AccrualAndFinanceClockTests|FullyQualifiedName~AccrualScheduleTests' \
  --logger 'console;verbosity=normal'
# 126 passed

dotnet test tests/CoreBanking.Contracts.Tests --no-build --no-restore --nologo \
  --logger 'console;verbosity=normal'
# 67 passed
```

The unchanged CI fast selector was extracted and executed exactly as follows:

```bash
python3 - <<'PY'
import re,subprocess
from pathlib import Path
selector=re.search(r"--filter '([^']+)'",Path('.github/workflows/core-banking-ci.yml').read_text()).group(1)
with Path('artifacts/slice7-fast.log').open('w') as output:
    code=subprocess.run(['dotnet','test','tests/CoreBanking.Tests/CoreBanking.Tests.csproj','--no-build','--no-restore','--nologo','--filter',selector,'--logger','console;verbosity=normal'],stdout=output,stderr=subprocess.STDOUT).returncode
print('Fast selector exit:',code)
for line in Path('artifacts/slice7-fast.log').read_text().splitlines():
    if any(s in line for s in ['Total tests:', 'Passed:', 'Failed:', '[FAIL]']): print(line)
PY
# exit 0; 143 passed, 0 failed/skipped

git diff --check
# passed

/opt/podman/bin/podman ps -a --filter name=finance-slice5- --format '{{.Names}}'
# no matching test containers remain; read-only check, no global cleanup
```

Detailed final logs are `artifacts/slice7-{build,portal,focused,contracts,fast}.log`.
Warnings are configured-feed `NU1507` and existing test-analyzer
`xUnit1051`/`xUnit2031` warnings at unchanged assertions/calls. No final selector
failed; no baseline failure is assumed or claimed. The unfiltered Aspire suite
and live shared Keycloak/RabbitMQ smoke were deliberately not run under the
no-shared-lifecycle-interference constraint.

Coverage includes actual BFF/direct service role matrices, absent/wrong/bank- and
sign-in-switched CSRF, absent/duplicate/malformed/boundary keys, strict bodies
and client/method/path allowlisting, canonical tenant/version/run key insertion,
exact/changed-fact/correlation replays, tenant/actor/operation isolation,
eight-way first-write races and conflicting-body races, receipt/outbox rollback,
fresh-host retries, a lost BFF response after admission followed by replay and
synchronous conflict, EOD start-only HTTP observation, both non-Development
environments, and unchanged sequential Accounts money/hold/idempotency guards.

## Changed-file inventory

38 implementation/test/documentation files; existing dirty Squad state was not
reset, restored, stashed or committed. A separate runtime-owned Backend decision
inbox entry records the admission/CSRF contract for coordinator review.

- `CoreBanking.slnx`.
- `src/CoreBanking.Processes/{CoreBanking.Processes.csproj,ProcessAdmission.cs}`.
- `src/CoreBanking.ServiceDefaults/ProcessHttp.cs`.
- `src/CoreBanking.Finance.Service/`: project file, `Program.cs`,
  `FinanceJobsIdentityProvider.cs`, `Persistence/MartenConfiguration.cs`,
  `Features/{TriggerEndOfDay,CloseAccountingPeriodEndpoint,IssueStatementEndpoint}.cs`.
- `src/CoreBanking.Accruals.Service/`: project file, `Program.cs`,
  `Persistence/MartenConfiguration.cs`,
  `Features/{RunDailyAccrualEndpoint,TriggerMonthEndCapitalization}.cs`.
- `src/CoreBanking.Portal/`: project file, `Program.cs`,
  `PortalAuthentication.cs`, `PortalHttp.cs`, `PortalReadRoutes.cs`,
  `PortalCsrfSessionBinding.cs`, `PortalProcessRoutes.cs`.
- `tests/CoreBanking.Portal.Tests/{PortalSecurityTests,PortalProcessTests}.cs`.
- `tests/CoreBanking.Tests/`: project file,
  `{AccrualBatchTests,FinanceAccrualsProductionHttpTests,FinanceSlice5Fixture,
  IdentityProbe,MonthEndCapitalizationTests,ProductSlice3Tests,ProcessTestKey,
  ProcessSlice7Fixture,ProcessSlice7Tests,BffProcessSlice7Tests,AccountWritesSlice7Tests}.cs`.
- This validation document.

Allowed scope choices: documented typed polling IDs instead of translating
`Location`; reuse of slice-6 Accruals discovery/read wiring; synthetic identity
and disabled broker transports for isolated HTTP/persistence validation.
No UI/seed work, statement reissue permission, concurrent-funds claim or live
shared-service restart was introduced.
