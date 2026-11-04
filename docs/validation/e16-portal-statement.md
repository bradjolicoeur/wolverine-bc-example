# E16 — Issued statement reviewed in the staff portal

**Validated:** 2026-11-04 (America/New_York)
**Result:** Passed the existing Finance period-close and statement-issuance
workflow, then read the exact issued statement through the portal's auditor
task using OIDC authorization-code + S256 PKCE sign-in.

This is a synthetic local demonstration. Requests used the existing Party,
Products, Accounts, Accruals, Finance, and portal BFF HTTP surfaces. The portal
was not used to issue the statement, no business endpoint was added, and no
database was read or written directly. The initial `202 Accepted` responses
mean queued only; completion was established by the subsequent API reads.

## Runtime and identity handling

Before startup, ports `18080–18088` and `15888` were clear and Podman had no
containers or volumes. The running `aspire-rosetta` machine was used with the
default Development launch profile:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project src/CoreBanking.AppHost
```

Default demo faults remained disabled. The portal was reached at
`http://localhost:18088`; the final browser sign-in used the `demobank`
`auditor1` fixture and resolved to tenant `demobank`, role `auditor`. The
auditor's password and all API/OIDC tokens remained in process memory and are
not recorded here. No raw runtime logs were saved.

## Synthetic account and month-end close

The setup date was **2026-09-29**, followed by the documented one-day period
**2026-09-30**. The account opened at 1,000.00 USD under a published Actual/365
product with a 0.365 annual rate. Party, product, account, and period IDs:

| Resource | ID / value | Observable evidence |
| --- | --- | --- |
| Tenant | `demobank` | Validated issuer and canonical tenant |
| Party | `13d4fd1d-772f-af3f-6f3b-2f3fbbe2628d` | Registration HTTP 201 |
| Onboarding case | `c5a04f9b-f1e9-47b5-9062-b2e6e4768b54` | HTTP 200, `Eligible` / `SYNTHETIC_APPROVED`, version 2, position 4 |
| Product | `4b1affe7-979f-ade0-fb8f-6821f58f603a`, version 1 | Published catalog entry; USD, effective 2026-01-01 |
| Account | `7bb11020-799c-592e-9fff-6492372ccc68` | Opened HTTP 201; opening balance and available balance 1,000.00 USD |
| Finance opening journal | Account stream `7bb11020-799c-592e-9fff-6492372ccc68` | HTTP 200; `synthetic-cash` +1,000.00 and `deposit-liability` -1,000.00 |
| Month-end period | `5d0f8784-1543-56ab-abd3-28d4679976c6` | Stable run key `demobank:2026-09-30:MonthEnd:calc-v1` |

The explicit daily accrual request returned HTTP 202 for
`demobank:2026-09-30:Daily:calc-v1`. The account transaction read then showed
one `InterestAccrued` transaction dated 2026-09-30 for **1.00 USD**
(transaction ID `fc3edf6e-a88b-58b3-abb9-c2289ba0d3e9`). Finance's trial balance
was current at projection 2 / target 2 and balanced to zero USD.

The Development-only month-end request returned HTTP 202, `queued`, with the
period ID above. The account transaction read then showed one
`InterestCapitalized` transaction for **1.00 USD** dated 2026-09-30
(transaction ID `5936345d-f035-5193-9602-b1241406fc38`). Replaying the identical
month-end body returned HTTP 202 with the same period ID and run key; the
projected account transaction count remained three with the same transaction
IDs. No claim is made here about internal inbox rows or receipt counts: they
have no public status endpoint and were not queried directly.

The Finance close request returned HTTP 202. The first closed-period read
returned 404 while the command was in flight; the next read returned HTTP 200
for the exact tenant, period, and one-day dates. It reported
`eventWatermark=2` and `trialBalanceWatermark=2`. This persisted close result,
not the 202 response, establishes that Finance completed its close validation.
The post-close trial balance was current at projection 3 / target 2 and
balanced to zero USD.

## Statement issuance and portal review

Using the existing Ops-only `POST /api/finance/statements` route for the closed
period returned HTTP 202, `queued`, with statement ID
`e86518bb-0f2a-4a62-9dcd-4e9b9eb95fbc`. No retry was made. The auditor then
signed into the portal with PKCE, entered the known account and statement IDs
in **Review the statement and Finance evidence**, and submitted **Read
statement**.

The portal BFF forwarded the auditor's validated request and received HTTP
200. The returned Finance contract matched:

| Check | Result |
| --- | --- |
| Tenant / account / statement | `demobank` / `7bb11020-799c-592e-9fff-6492372ccc68` / `e86518bb-0f2a-4a62-9dcd-4e9b9eb95fbc` |
| Product / currency | `4b1affe7-979f-ade0-fb8f-6821f58f603a`, version 1 / USD |
| Period | 2026-09-30 through 2026-09-30 |
| Current immutable revision | 1; one revision returned |
| Statement projection | position 4 / target 4; `isFresh=true` |
| Finance event position | 4 |
| Revision watermarks | event 2 / trial-balance projection 3 |
| Statement line | 2026-09-30, `deposit-liability`, **+1.00 USD** |
| Period net | **+1.00 USD** |

The browser screenshot shows the auditor task, exact account and statement
IDs, revision/freshness fields, and the returned immutable revision with its
synthetic statement line:

![Auditor portal displaying the issued synthetic statement](e16-portal-statement.png)

The portal remains read-only for statement review: issuance and period close
remain Ops/Finance API operations. There is still no statement list/search
route; presenters must hand the auditor the known account and statement IDs.

## Cleanup and scope

The validation-owned AppHost was stopped after evidence capture. Final checks
found ports `18080–18088` and `15888` clear, no AppHost/DCP process, and no
Podman containers or volumes. No database reset, queue purge, container/volume
deletion, or unrelated process stop was performed.

This report validates the actual local PKCE-to-BFF-to-Finance statement read
for one synthetic statement. It does not expand portal functionality, claim
customer statements or regulatory/accounting suitability, or replace the
separate E10 month-end validation.
