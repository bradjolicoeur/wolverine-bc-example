# E10-S2 month-end capitalization and Finance close walkthrough

**Validated:** 2026-10-31 (America/New_York)
**Runtime window:** 14:22:19–14:32:09 EDT
**Result:** Passed the direct HTTP daily-accrual prerequisite, month-end
capitalization, stable-key replay, and one-day Finance close against a
validation-owned AppHost.

This is actual loopback HTTP and read-only event/document SQL evidence. No
Aspire test proxy or in-process test host was used. The HTTP `202` responses
below mean queued, not completed.

## Runtime and identity handling

Before startup, there were no listeners on ports `18080–18087`, no AppHost/DCP
process, no Podman containers, and no Podman volumes. The documented Podman
environment and default launch profile were used with:

```sh
dotnet run --project src/CoreBanking.AppHost
```

The owned AppHost started at 14:22:19 EDT. Keycloak discovery and the
Accounts, Finance, Party, Products, and Accruals health endpoints returned
HTTP 200 before the walkthrough requests. A first readiness probe happened
while startup was still in progress; no business request was sent until all
health checks passed.

The runtime created its PostgreSQL, RabbitMQ, Keycloak, and tunnel-proxy
resources. Requests went directly to the documented local service ports.
Fixture credentials came only from the checked-in disposable `demobank` realm
and tokens were acquired and held in memory. No token responses, passwords,
bearer headers, connection strings, or serialized message payloads were
printed or saved. The read-only SQL checks targeted the PostgreSQL container
owned by this AppHost and selected only event names, IDs, counts, and required
receipt fields.

## Synthetic setup and daily prerequisite

The completed business date was **2026-09-30** in `America/New_York`, before
the current date's 17:00 New York daily schedule. Each product was published
effective 2026-01-01. The three accounts opened on 2026-09-29 with a synthetic
1000-unit opening balance and a 0.365 Actual365 annual rate, producing positive
one-day interest without depending on prior activity.

| Setup | Direct result |
| --- | --- |
| Party registration | HTTP 201; Party `b6adf271-bfc4-252a-8e15-e1826c04604c`; onboarding case `47cdc548-b7d6-40fe-9cf4-e06b1c9007a4`. The direct onboarding GET returned HTTP 200, `Eligible` / `SYNTHETIC_APPROVED`, version 2, position 12. |
| USD product/account | Product `583b5ce7-e251-9d3b-69ab-7b8efe2f4ebc`; version 1 defined and published; account `84378865-0df0-5cd3-a4be-8b91004232b5`. |
| CAD product/account | Product `f93fb2c1-6577-e843-fdc9-7cbdfdd0ecc6`; version 1 defined and published; account `56884faf-7323-5c7a-8822-84edf3fd6109`. |
| EUR product/account | Product `8a61f1f4-2ad7-9460-8639-c61f78fb9f84`; version 1 defined and published; account `197ca514-fa55-56ec-a9e2-d5b9f9b9373b`. |
| Product and account gates | Draft/read/terms/publish returned HTTP 201/200/201/200 for each currency. The catalog first returned HTTP 200 without the new rows; its next read showed all three published version-1 products. Each account open returned HTTP 201. Account balance and opening Finance journal reads returned HTTP 200; opening journals were balanced. |

An initial setup attempt exhausted its onboarding read gate by issuing ten
immediate 404 reads; it was stopped. A separate fresh synthetic Party used an
unsupported KYC document value and returned `Ineligible`; no account was opened
for it. The successful run used the documented `DEMO-APPROVE-E10` fixture
document and a new unique setup namespace. No failed request was replayed with
changed data.

The explicit daily request returned **HTTP 202**, `queued`, for
`demobank:2026-09-30:Daily:calc-v1`. Finance persisted one completion receipt
per product/currency, each with `AccountsProcessed=1` and `TotalInterest=1.00`.
Direct account transaction GETs returned HTTP 200 with exactly one positive
`InterestAccrued` transaction dated 2026-09-30 for 1.00 per account:

| Currency | Interest source event |
| --- | --- |
| USD | `ae31f102-075e-5d66-aa31-e4491a18f87d` |
| CAD | `a7383af0-feaf-52aa-8e3e-1426b630c723` |
| EUR | `55234175-60ab-507c-9091-a40a571f20e3` |

Each corresponding Finance journal GET returned HTTP 200 with two lines
balancing to zero. The auditor trial-balance GET returned HTTP 200,
`isCurrent=true`, projection position 6 / target 6, and zero net balance in
USD, CAD, and EUR.

## Month-end capitalization and receipts

The Development-only operations request
`POST /api/dev/tenants/demobank/accruals/month-end` with
`{"businessDate":"2026-09-30"}` returned **HTTP 202** and
`status=queued`. Its stable root run key was
`demobank:2026-09-30:MonthEnd:calc-v1`; returned `periodId` was
`5d0f8784-1543-56ab-abd3-28d4679976c6`.

The Accruals stream for that period contained ten events: one batch start,
three `CapitalizationRequested` facts (USD/CAD/EUR, 1.00 each), the request
checkpoint, three account acknowledgements, one batch-applied event, and one
`PeriodCapitalizationCompletionPublished`. Each account stream contained one
`InterestAccrued` and one `InterestCapitalized` posting dated 2026-09-30; the
account transaction GETs returned HTTP 200 and showed both once per account.

Finance persisted exactly three `PeriodCapitalizationCompletionReceipt`
documents. All shared the returned `periodId`, correlation ID
`5d0f8784-1543-56ab-abd3-28d4679976c6`, and business date. Each receipt reported
one account and 1.00 capitalized:

| Currency | Receipt run key |
| --- | --- |
| USD | `demobank:2026-09-30:MonthEnd:calc-v1:currency-USD` |
| CAD | `demobank:2026-09-30:MonthEnd:calc-v1:currency-CAD` |
| EUR | `demobank:2026-09-30:MonthEnd:calc-v1:currency-EUR` |

The capitalization source-event IDs had zero Finance journal-stream events.
This walkthrough therefore distinguishes the daily `InterestAccrued` facts,
which each had one balanced Finance GL journal, from `InterestCapitalized`,
which updated the account stream and produced Finance completion receipts.
The Finance trial balance remained current and balanced before close.

## Stable-key replay and close

Before replay, the period stream had 10 events, each account stream had 3
events, Finance had one opening and one daily accrual journal per account, and
the period had exactly three capitalization receipts. The identical
month-end-date POST returned **HTTP 202** with the same `periodId` and root
`runKey`. Read-only inbox inspection showed new `RunPeriodCapitalization` and
`DispatchCapitalizationBatch` envelopes, both `Handled`. After replay, the
period remained at 10 events, each account remained at 3 events, each daily
journal remained at one, and the receipt count remained three.

After confirming those gates and the fresh balanced trial balance, Finance
close returned **HTTP 202**, `queued`. The auditor period GET returned
**HTTP 200** for the one-day 2026-09-30 period with `eventWatermark=6` and
`trialBalanceWatermark=6`. A read-only Finance event query confirmed one
`AccountingPeriodClosedEvent` with the same dates and watermarks. The final
trial-balance GET returned **HTTP 200**, `isCurrent=true`, projection position
7 / target 6, and zero net balance in each of USD, CAD, and EUR. The position
exceeded the journal target because the close event itself advanced the event
store; the check used `projectionPosition >= projectionTargetPosition`, not
`eventStorePosition`.

## Cleanup and limits

The exact validation-owned AppHost process received SIGINT after evidence
capture. Aspire removed its session-lifetime containers. Final checks found
no AppHost/DCP process, listener on ports `18080–18087`, Podman container, or
Podman volume. No reset, purge, manual container/volume deletion, or unrelated
process stop was performed.

This validates the five request walkthrough flows collectively only to the
extent covered by their individual reports. It does **not** validate
CritterWatch navigation, browser authorization-code/PKCE login, in-flight
service-restart recovery, the full authorization/tenant matrix, or raw Marten
authorization-header inspection. The earlier authorization walkthrough also
lacked a complete pre-start Podman inventory, so it is not claimed as a
verified empty-container clean-data start.
