# 04 — Sign-in and authorization walkthrough

Use [the request file](04-sign-in-and-authorization.http) with the VS Code REST
Client extension. This is a **manual, response-gated role demonstration**, not
an unattended runner: send one request at a time, inspect its status, and never
use “Send All”. The file contains no password, token value, or token-issuance
request. It uses only bearer tokens inherited from the local process
environment.

## Before sending

- Use the already-running local AppHost and the
  [README readiness guidance](../../README.md#prerequisites-and-run). Do not
  start or reset services, compete with the shared AppHost, or run these
  requests against a non-local environment.
- Set short-lived tokens privately in the process environment consumed by the
  REST Client: `DEMO_DEMOBANK_TELLER_TOKEN`,
  `DEMO_DEMOBANK_CUSTOMER_TOKEN`, `DEMO_DEMOBANK_OPS_TOKEN`,
  `DEMO_DEMOBANK_AUDITOR_TOKEN`, and `DEMO_HARBORCU_TELLER_TOKEN`. Obtain them
  only through a private, approved credential-aware flow that does not print or
  save token responses. Do not put credentials in this file, shell history,
  arguments, `.http` environment files, committed settings, request exports,
  logs, or screenshots. Remove the environment values after use.
- Set `DEMO_ACCOUNT_ID` to an existing synthetic Demo Bank account GUID, such
  as one created by the [first-account walkthrough](01-open-account.md). The
  teller and ops account reads (and the unauthenticated/cross-bank controls)
  expect that route id to exist. The HarborCU request is expected to be
  rejected from its validated issuer/tenant mismatch before the account is
  loaded.
- Optional step 7 needs an existing account whose stored `partyId` equals
  customer1's seeded `party_id`,
  `11111111-1111-1111-1111-111111111111`. The realms seed customer identities
  and ownership claims, **not customer-owned accounts**. If no such account is
  available, skip step 7; do not present a missing-account response as proof of
  an ownership denial. The README's synthetic Party-to-Accounts example
  explains the explicit eligibility and account-opening prerequisites.
- This script contains no EOD request. The existing
  [EOD walkthrough](02-end-of-day.md) documents the actual `ops` human-triggered
  `POST /api/ops/eod`: Finance obtains the realm-specific `finance-jobs`
  service identity internally and records both that service actor and the
  initiating ops user. There is no separate public service-identity API.

The [README identity table](../../README.md#prerequisites-and-run) lists
selected local users; the linked
[E11 identity fixture inventory](../../docs/validation/e11-identity.md) has the
complete realm fixture details. The README's
[authorization matrix](../../README.md#synthetic-account-to-journal-demo)
describes the full policy surface. Both realms seed `customer`, `teller`,
`customer-service`, `ops`, and `auditor`, along with separate service
identities. The script demonstrates selected read-only distinctions, not every
policy or workflow.

## Requests and response gates

| Step | Expected result and meaning |
| --- | --- |
| 1. No token | **401** from the protected named-bank account route. No `Authorization` header is sent. |
| 2. Demo Bank teller | **200** for an existing account in the teller's bank. |
| 3. Demo Bank teller on trial balance | **403** because Finance trial balance requires `auditor`. |
| 4. Demo Bank customer on trial balance | **403** for the same auditor-only policy. This does not test account ownership. |
| 5. Demo Bank auditor | **200** from the auditor-only trial-balance route; inspect `tenantId` but treat `isCurrent` only as projection-freshness evidence. |
| 6. Demo Bank ops | **200** for the existing account; `ops` is an account-read role. |
| 7. Optional Demo Bank customer | **200** only if the existing account's stored `partyId` equals the validated token `party_id`. **404** also represents an absent account and is not sufficient evidence of a customer ownership denial. |
| 8. HarborCU teller on the explicit Demo Bank account route | **403** because the validated HarborCU identity does not match route tenant `demobank`; the named-tenant guard runs before the account lookup. |

Stop on an unexpected status, a different tenant, or a token that is not for
the role and realm named in that step. A **401** means the request was not
authenticated; **403** is the expected role or explicit route-tenant denial;
**404** is resource/ownership ambiguity on the customer account route, not a
generic substitute for authorization failure. Do not infer that the complete
authorization matrix has been proven by these selected requests.

## Verification boundary

The request sequence and expected statuses were checked statically against the
routes, policies, README role matrix, and local realm fixtures. No request was
sent, and no shared AppHost or other runtime was started, reset, or tested.
Therefore this artifact is **not runtime evidence** for any role policy, token,
tenant boundary, customer ownership, startup, or end-to-end behavior.
