# 04 — Sign-in and authorization walkthrough

Use [the request file](04-sign-in-and-authorization.http) with the VS Code REST
Client extension. This is a **manual, response-gated role demonstration**, not
an unattended runner: send one request at a time, inspect its status, and never
use “Send All”. The file contains no password or token value. It uses only
short-lived bearer tokens inherited from the local process environment.

## Before sending

- Use the already-running local AppHost and the
  [README readiness guidance](../../README.md#prerequisites-and-run). Do not
  start or reset services, compete with the shared AppHost, or run these
  requests against a non-local environment.
- Set short-lived tokens privately in the process environment consumed by the
  REST Client: `DEMO_DEMOBANK_TELLER_TOKEN`,
  `DEMO_DEMOBANK_CUSTOMER_TOKEN`,
  `DEMO_DEMOBANK_CUSTOMER_SERVICE_TOKEN`, `DEMO_DEMOBANK_OPS_TOKEN`,
  `DEMO_DEMOBANK_AUDITOR_TOKEN`, and `DEMO_HARBORCU_TELLER_TOKEN`. Obtain them
  only through a private, approved credential-aware flow that does not print or
  save token responses. Do not put credentials in this file, shell history,
  arguments, `.http` environment files, committed settings, request exports,
  logs, or screenshots. Remove the environment values after use.
- Set `DEMO_ACCOUNT_ID` to an existing synthetic Demo Bank account for the
  read-policy checks. Set `DEMO_CUSTOMER_OWNED_ACCOUNT_ID` to an existing
  account whose stored `partyId` equals customer1's seeded `party_id`,
  `11111111-1111-1111-1111-111111111111`. Set
  `DEMO_OTHER_PARTY_ACCOUNT_ID` to an existing Demo Bank account with a
  different stored `partyId`. Step 12 checks this second account with a teller
  before step 13 interprets the customer's **404** as an ownership denial.
- The realm fixtures seed customer identities and ownership claims, **not
  customer-owned accounts**. Create the accounts through the normal Party
  eligibility, published Product, and teller account-opening flow; do not
  bypass eligibility or infer ownership from a missing account.
- Steps 15–18 use deliberately invalid account-opening input and require
  **403** before any business write. If any response differs, stop. Steps
  19–22 are read-free authorization checks and must each return **403**.
- Set a unique non-secret `DEMO_RUN_ID` for step 23's required HTTP admission
  key. Same-key, same-payload admission replays the original response; a fresh
  key creates a separate job.
- Step 23 is an ops-triggered EOD request. Send it only once,
  retain its returned `jobId`, then use steps 24–25 to inspect the audit gate.
  Do not repeat the POST to check progress. Finance obtains and validates the
  realm-specific `finance-jobs` service identity internally; the script never
  requests or exposes a service token. The resulting audit record proves job
  acceptance/provenance, **not** completion of a multi-stage close. The
  separate [EOD walkthrough](02-end-of-day.md) documents the daily accrual
  workflow.

The [README identity table](../../README.md#prerequisites-and-run) lists
selected local users; the [E11 identity fixture inventory](../../docs/validation/e11-identity.md)
has the complete realm fixture details. The README
[authorization matrix](../../README.md#synthetic-account-to-journal-demo)
lists the account-read, account-opening, and Finance permissions. These
requests exercise that documented role slice; they do not prove every
token-validation, message-provenance, or business-operation policy.

## Requests and response gates

| Step | Expected result and meaning |
| --- | --- |
| 1. No token | **401** from the protected named-bank account route. No `Authorization` header is sent. |
| 2. Demo Bank teller | **200** for an existing account in the teller's bank. |
| 3. Demo Bank customer-service | **200** for an existing same-bank account; account access is read-only for this role. |
| 4. Demo Bank ops | **200** for an existing account in the ops user's bank. |
| 5. Demo Bank auditor | **200** for an existing account in the auditor's bank. |
| 6–8. Teller, customer, and customer-service on Finance trial balance | **403** for each; FinanceRead permits ops and auditor. |
| 9. Demo Bank ops on trial balance | **200**; inspect `tenantId=demobank`. |
| 10. Demo Bank auditor on trial balance | **200**; inspect `tenantId=demobank`. `isCurrent` describes projection freshness, not whether the auditor policy worked. |
| 11. Demo Bank customer on its owned account | **200** only when the stored account `partyId` equals the validated customer token's `party_id`. |
| 12–13. Teller existence control, then customer on another party's account | Teller **200** confirms the account exists; customer **404** means the customer cannot read that existing other-party account. The control is essential because the endpoint also returns **404** for an absent account. |
| 14. HarborCU teller on the explicit Demo Bank account route | **403** because the validated HarborCU identity does not match route tenant `demobank`; the named-tenant guard runs before account lookup. |
| 15–18. Customer, customer-service, ops, and auditor attempting account opening | **403** for each. The invalid body ensures a policy regression cannot accidentally create an account. Teller account opening is demonstrated by the first-account walkthrough. |
| 19–22. Teller, customer, customer-service, and auditor attempting EOD | **403** for each; only `ops` may trigger Finance EOD. |
| 23. Demo Bank ops triggers EOD | **202** with a new `jobId`; send this request only once. |
| 24. Ops reads the EOD audit record | **200**; verify tenant `demobank`, service actor `finance-jobs` and its Demo Bank issuer, initiating actor `ops1` and its Demo Bank issuer, and distinct non-empty service and human subject IDs. |
| 25. Auditor reads the ops-only EOD audit route | **403** for the existing job ID. |

Stop on an unexpected status, a different tenant, or a token that is not for
the role and realm named in that step. A **401** means the request was not
authenticated; **403** is the expected role or explicit route-tenant denial;
**404** is resource/ownership ambiguity unless step 12 has confirmed that the
other-party account exists. Do not infer that the complete authorization
matrix has been proven by these selected requests.

## Verification boundary

Direct HTTP revalidation on **2026-11-14** passed all **25** steps against a
fresh validation-owned AppHost, including ops trial-balance **200** under the
current `FinanceRead` policy (ops and auditor). Customer ownership used the
seeded Party ID through real eligibility; the EOD audit confirmed both actors,
issuers, and distinct non-empty subjects. No authorization policy was changed.

The request sequence is checked against the routes, policies, README role
matrix, and local realm fixtures. Its runtime evidence is recorded in
[the E10 authorization walkthrough validation](../../docs/validation/e10-authorization-walkthrough.md).
The report includes a clean-start rerun with a complete pre-start listener,
process, container, and volume inventory. That evidence covers this documented
25-request HTTP sequence only; bearer-token checks do not validate the browser
authorization-code/PKCE flow, the full token-negative/provenance matrix, or
imply that a banking UI exists.
