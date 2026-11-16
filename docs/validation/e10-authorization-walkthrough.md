# E10-S2 sign-in and authorization walkthrough

## Current-policy revalidation (2026-11-14)

A fresh validation-owned AppHost passed all 25 direct HTTP steps sequentially.
Steps 6–8 returned **403**; step 9 (ops) and step 10 (auditor) returned **200**
with `tenantId=demobank`, matching the current `FinanceRead` policy. This
supersedes the historical auditor-only expectation below; no policy changed.
Customer ownership used seeded Party `11111111-1111-1111-1111-111111111111`
after actual Party onboarding returned `Eligible` / `SYNTHETIC_APPROVED`.
The other-party teller **200** / customer **404** and cross-bank **403** passed.
EOD job `574f5041-4776-46ad-9bf2-6864a188419a` returned **202**, its ops
audit read **200**, and the auditor read **403**. In-memory assertions verified
`finance-jobs`, `ops1`, both Demo Bank issuers, and distinct non-empty subjects.
This rerun did not inspect raw event headers or browser PKCE.

## Historical validation

**Validated:** 2026-10-31 (America/New_York; clean-start rerun 14:47–14:54 EDT)

**Result:** The clean-start rerun passed all 25 documented direct HTTP gates,
including account-read/opening roles, auditor-only trial balance, customer
ownership, explicit cross-bank denial, and ops-only Finance EOD service/
initiator audit. It also checked the corresponding allowlisted raw Marten
event headers without exposing subject values. This closes the documented
authorization walkthrough's clean-start evidence gap; it does not claim the
full token-negative/provenance matrix or browser PKCE flow.

## Clean-start rerun (2026-10-31)

### Runtime and data provenance

At 14:47:28 EDT, the explicit pre-start inventory found no listeners on ports
`18080–18087` or dashboard port `15888`, no active AppHost/DCP process, no
Podman containers (`podman ps -a`), and no Podman volumes (`podman volume
ls`). `podman` was available at `/opt/podman/bin/podman`. The documented
environment (`PATH=/opt/podman/bin:$PATH`,
`ASPIRE_CONTAINER_RUNTIME=podman`) and default launch profile were used with
`dotnet run --project src/CoreBanking.AppHost`; the tracked AppHost started at
14:48:10 EDT. This was an empty-container/empty-volume start, not a reset of
existing application data.

Keycloak discovery and the Accounts, Finance, CritterWatch, Party, Products,
and Accruals health endpoints all returned HTTP 200 before the walkthrough
requests. All business requests went directly to the documented loopback
service ports. No test host, Alba/TestServer, Aspire test proxy, or integration
test host was involved.

The exact AppHost process received SIGINT after validation; Aspire removed its
session-lifetime containers and generated volume. DCP helpers spawned by this run had exited during shutdown or were stopped by
their exact PIDs. Final checks found no AppHost/DCP process, listener on ports
`18080–18087` or `15888`, Podman container, or Podman volume. A pre-existing
Aspire CLI process was left untouched. No unrelated process or resource was
stopped or deleted. The final inventory was measured at 14:54:07 EDT.

Tokens were obtained from the checked-in disposable realm fixtures and held
only in memory. In-memory claims were checked for each expected issuer,
tenant, API audience, role, and the customer's `party_id`; successful API
requests were also validated by the services' signature and issuer checks.
Passwords, token responses, bearer values, authorization headers, connection
strings, and subject values were not printed or persisted.

### Synthetic prerequisites

The customer-owned Party used the seeded customer1 `party_id`,
`11111111-1111-1111-1111-111111111111`; a second distinct synthetic Party was
registered for the ownership-denial control. Both followed the normal Party
registration and onboarding path (HTTP 201, then HTTP 200
`Eligible`/`SYNTHETIC_APPROVED`). The ops user drafted a synthetic USD
Product (HTTP 201), read its new aggregate (HTTP 200), defined version 1
(HTTP 201), published it (HTTP 200), and observed it in the published catalog
(HTTP 200). The teller opened one account for each eligible Party through the
normal Accounts API (HTTP 201 each). No store inserts or eligibility bypasses
were used.

Non-secret run namespace: `e10-s2-authz-rerun-f629218deb0e`.
The 25 direct requests completed at 14:49:57 EDT.

### Direct request results

The 25 requests in
[`04-sign-in-and-authorization.http`](../../scripts/demo/04-sign-in-and-authorization.http)
were sent sequentially, with the job-triggering POST sent exactly once:

| Steps | Direct result |
| --- | --- |
| 1. Unauthenticated named-bank account read | HTTP **401** |
| 2–5. Teller, customer-service, ops, and auditor reading the same-bank account | HTTP **200** for each |
| 6–9. Teller, customer, customer-service, and ops on auditor-only trial balance | HTTP **403** for each |
| 10. Auditor on trial balance | HTTP **200**, `tenantId=demobank` |
| 11. Customer reading the account owned by its validated `party_id` | HTTP **200** |
| 12–13. Teller existence control, then customer reading the other Party's account | Teller **200**; customer **404** |
| 14. HarborCU teller on the explicit Demo Bank account route | HTTP **403** |
| 15–18. Customer, customer-service, ops, and auditor attempting account opening | HTTP **403** for each |
| 19–22. Teller, customer, customer-service, and auditor attempting EOD | HTTP **403** for each |
| 23. Ops triggers Finance EOD | HTTP **202**, job `99f2b2db-3e3d-46d2-b311-d6aac3ce8ec9` |
| 24. Ops reads the persisted EOD audit record | HTTP **200**; tenant, service actor/issuer, initiator actor/issuer, and distinct non-empty service and initiator subjects all passed in-memory assertions |
| 25. Auditor reads the ops-only EOD audit route | HTTP **403** |

The customer's own-account **200** and teller-confirmed other-account **200**
followed by customer **404** establish the ownership boundary without
confusing a missing account with an ownership denial.

### Raw event-header evidence

A read-only query against the AppHost-owned `finance-demobank` database found
exactly one `end_of_day_run_started` event for the accepted job. Assertions
over only the allowlisted header fields passed: `actor_kind=service`,
`service_actor_id=finance-jobs`, the Demo Bank service issuer, non-empty
service subject, `initiator_actor=ops1`, the Demo Bank initiator issuer,
non-empty initiator subject, distinct service/initiator subject values, and
`tenant_id=demobank`. Subject values and the raw event payload were neither
printed nor saved. This verifies the selected event-header audit metadata and
does not imply completion of a multi-stage EOD close.

## Earlier direct run (inventory incomplete; retained history)

Before startup, listener checks for ports `18080–18087` and the AppHost process
check found no active local runtime. The documented Podman environment
(`PATH=/opt/podman/bin:$PATH`, `ASPIRE_CONTAINER_RUNTIME=podman`) and default
launch profile were used with `dotnet run --project src/CoreBanking.AppHost`.
Keycloak discovery and the Accounts, Finance, Party, Products, and Accruals
health endpoints returned HTTP 200 before the validation requests.

The initial pre-start inventory command did not have Podman on `PATH`, so this
run does **not** claim a complete pre-start container/volume inventory. The
resources observed afterward were associated with the tracked AppHost process
and its Aspire resource labels; no unrelated process or container was stopped.

All application requests went directly to the documented loopback service
ports. No Alba/TestServer, Aspire test proxy, or integration-test host was
used. The direct driver read only the checked-in disposable local realm fixture
credentials, requested role tokens from their matching local realm endpoints,
checked tenant, API audience, and role claims in memory, and sent the requests
sequentially. Successful protected requests were also accepted by the
services' configured signature and issuer validators.
Passwords, token responses, bearer values, authorization headers, and database
connection strings were not printed or persisted.

This run validates bearer-token authentication and API authorization, not the
browser authorization-code/PKCE exchange. There is no banking UI, and no
browser login was performed or claimed.

## Synthetic prerequisites

Customer1's known fixture Party ID,
`11111111-1111-1111-1111-111111111111`, was registered through the normal
Demo Bank teller Party API and passed the `state=Eligible` /
`reasonCode=SYNTHETIC_APPROVED` onboarding gate. A second, distinct synthetic
Party was registered and passed the same gate for the ownership-denial
control. An initial validation helper looked for `status`/`decision` instead
of the response contract's `state`/`reasonCode`, and timed out after the
successful Party registration. After correcting the helper's field names, the
read confirmed eligibility; no duplicate Party was posted, and no account
was opened before that check.

Using the normal ops Product APIs, the run drafted a synthetic USD product
(HTTP 201), defined version 1 (HTTP 201), and published it (HTTP 200). The
teller then opened one account for each eligible Party (HTTP 201 each), after
the Accounts eligibility data was available:

- Customer-owned account: `adf1fddd-47e8-5e16-9a32-a4afcb494227`
- Other-party control account: `53cf722d-405a-5ee9-b236-173b40176d68`
- Product: `f96ffa8d-cd20-d930-2d3f-42c66e01b181`
- Non-secret run namespace: `e10-s2-authz-20261031-1164320d`

These are synthetic local records created for this validation. The account
records were created by the supported HTTP flow, not inserted into a store or
given an eligibility bypass.

## Direct request results

| Gate | Direct result |
| --- | --- |
| Unauthenticated named-bank account read | HTTP **401** |
| Teller, customer-service, ops, and auditor reading a same-bank account | HTTP **200** for each |
| Customer reading its own account | HTTP **200** |
| Teller reading the other-party control account, then customer reading that same account | Teller **200** confirms existence; customer **404** denies access to the existing account |
| Teller, customer, customer-service, and ops on Finance trial balance | HTTP **403** for each |
| Auditor on Finance trial balance | HTTP **200** |
| HarborCU teller on the explicit Demo Bank account route | HTTP **403** |
| Customer, customer-service, ops, and auditor attempting account opening with deliberately invalid input | HTTP **403** for each; teller account opening was separately exercised for both valid synthetic accounts |
| Teller, customer, customer-service, and auditor attempting Finance EOD | HTTP **403** for each |
| Ops Finance EOD trigger | HTTP **202**, job `7a5523e3-57c8-434f-9f8a-31375994de3d` |
| Ops reading that EOD audit record; auditor reading the ops-only route | Ops **200**; auditor **403** |

In a focused read-only follow-up on a separate local AppHost run, the auditor's
trial-balance request returned HTTP **200** with `tenantId=demobank` and
`isCurrent=true`. The latter is projection freshness only; it is not
authorization evidence.

The ownership check used a real existing other-party account. The same
customer token returned **200** for the account whose persisted `partyId`
matches its validated `party_id`, and **404** for the teller-confirmed
different-party account. This avoids treating an absent-account response as
proof of ownership enforcement.

For the accepted EOD job, the Finance GET response exposed tenant
`demobank`, service actor `finance-jobs`, the Demo Bank issuer, initiating
actor `ops1` and its Demo Bank issuer, and distinct non-empty service and
initiator subjects. The asserted values were retained only as boolean
pass/fail checks; subject IDs and credentials were not printed. This verifies
the persisted EOD event's service-versus-human audit **payload** through the
HTTP read endpoint. Raw Marten event-header metadata was not independently
queried. EOD acceptance/audit is not evidence that a multi-stage close
completed; the daily accrual is a separate workflow.

## Earlier-run limits (historical)

The earlier run did not exercise every route or token-validation negative case:
wrong audience, unknown issuer, short-lived/expired tokens, all message
provenance checks, or browser PKCE login remain outside this walkthrough.
Its EOD service/initiator payload was checked through the public read endpoint
only, not raw database metadata. The clean-start rerun above resolves that
specific header-evidence gap for the documented EOD audit fields.

After evidence capture, the exact AppHost process received SIGINT and Aspire
removed its session-lifetime containers and volumes. DCP helpers remained
after host shutdown; their ownership was matched to the just-stopped AppHost
through process start times and the created-container labels, then the exact
helper PIDs were stopped. Nothing was manually deleted. Before the focused
read-only follow-up, correct-path Podman inventory and port checks confirmed
no containers, volumes, or listeners. Final checks after both runs found no
AppHost/DCP process, listener on ports `18080–18087`, Podman container, or
Podman volume. No unrelated process, container, or volume was stopped or
removed.

Those are historical first-run cleanup records, not the clean-start rerun
provenance above. The month-end and CritterWatch validations are recorded in
their separate reports. Browser authorization-code/PKCE, the full
token-negative/provenance and authorization/tenant matrices, and in-flight
service-restart recovery remain outside the five documented HTTP walkthrough
criteria.
