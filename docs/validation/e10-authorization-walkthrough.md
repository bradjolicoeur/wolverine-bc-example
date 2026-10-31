# E10-S2 sign-in and authorization walkthrough

**Validated:** 2026-10-31 (America/New_York)

**Result:** Passed the documented account-read/opening role gates, auditor-only
trial-balance policy, customer ownership check, explicit cross-bank denial,
and ops-only Finance EOD service/initiator audit response using direct local
HTTP. This validates the authorization slice in
[`04-sign-in-and-authorization`](../../scripts/demo/04-sign-in-and-authorization.md);
it does not close E10-S2's “validate every walkthrough” item.

## Runtime and identity handling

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

## Limits and remaining E10-S2 work

This run does not exercise every route or token-validation negative case:
wrong audience, unknown issuer, short-lived/expired tokens, all message
provenance checks, or browser PKCE login remain outside this walkthrough.
The EOD service/initiator payload was checked through its public read
endpoint, not by reading raw database metadata.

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

The `05-month-end-close` walkthrough and CritterWatch navigation remain
unvalidated. Therefore E10-S2's overall **“validate every walkthrough”**
checkbox remains open.
