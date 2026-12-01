# Staff Portal usage

The local staff Portal is served by the AppHost at `http://localhost:18088`.
It is a synthetic teaching application, not a production banking interface.
Use only invented customer details and the local fixture accounts.

## Sign-in and role handoff

Sign in normally through the Demo Bank or Harbor Credit Union link. The Portal
shows the bank, username, signed-in role, and role claims from its server-side
session. A task link cannot grant access or change roles. Finance tasks use the
existing `ops` claim; the session’s Development month-end capability is UI
guidance, not authorization.

For demonstrations, use a separate **persistent browser profile** for each
role/bank identity. Keep the Presenter overview open to share ordinary task
instructions, then open the same Portal origin manually in the intended
profile. Tabs in one profile share cookies, and incognito windows may share a
cookie jar; signing in as another role can replace the identity in every tab.
Sign out through the protected form before changing banks. Access-token expiry
requires signing in again.

Share only synthetic resource references and task instructions. A receiving
profile resolves resources through its own signed-in bank; a foreign-bank ID
does not switch tenants. Never share bearer tokens, cookies, CSRF values,
session identifiers, or links containing them. The Portal does not automate
profile launch or role impersonation.

## Customer onboarding and account opening

1. **Onboard** accepts ordinary customer names and document references without
   mandatory demo prefixes. Both fields are required and limited to 128
   characters. Review and confirm the details. `DEMO-APPROVE-…` selects simulated
   approval; any other valid reference selects simulated rejection, not real KYC.
   The Portal reports the separate Party-owned onboarding read; it does not
   infer eligibility from a registration response.
2. **Open account** searches the signed-in Party directory by customer name.
   Pick an Eligible result, choose a published product effective on the explicit
   bank business date, and review the opening. The suggested opening is
   `$500.00`; `$0.00` is valid.
3. Confirm once. The Account API revalidates eligibility and product terms.
   The returned account reference and separate Accounts balance read are shown
   as distinct evidence. An absent account or a delayed projection is not
   presented as a successful outcome.

The Products task can browse the live catalog. Operations can optionally
prepare a product by supplying its name, type, unique tenant-local friendly
code, effective date, currency, rate, day-count convention, and rounding
policy. The flow uses the product ID and version returned by the Products API;
it never asks the operator to invent identifiers. The submitted draft request
uses an idempotency key and an explicit same-key replay returns the same
product ID. Terms and publish requests are not automatically retried: if a
response is uncertain, read the Products aggregate before taking another
action. Publication alone is not shown as selectable until the effective-date
Products read contains that exact published version. Refresh the effective
product list for the desired bank business date, then select the returned
product for account opening. The Account API still revalidates the terms.

## Explore accounts without a customer search

Open **Accounts** in the navigation or **Browse accounts** from Tasks. All four
staff roles can browse the signed-in bank's accounts in pages of 20, including
synthetic seeded accounts and newly opened accounts. Each row shows the current
Party display name, Accounts reference/product label, observed current balance,
currency and status. Previous/Next reaches the other pages; Refresh explicitly
reads the current page again. No name or fixture identifier is required.

**View details** retains the customer and account context and reads the existing
Accounts details, balance and observed transaction APIs. **Back to accounts**
returns to the same browse page. This is read-only for every role and does not
grant deposit, withdrawal or opening permissions. Bank/session changes discard
the browser's account list and selection; obsolete navigation responses cannot
replace a newer page or detail observation.

Accounts remains the balance authority, while the BFF resolves Party summaries
once per distinct customer on the bounded page (at most 100 through the API).
`GET /bff/accounts?page=1&pageSize=20` derives the bank from the signed session;
it forwards to `GET /api/tenants/{tenantId}/accounts` under the existing
`AccountDirectoryRead` policy. Accounts pages its transactional directory and
batch-reads only balance summary fields from its own async projection; it never
queries Party storage or loads every account's transaction history for the list.
The BFF uses the existing Party summary API, not a second name store.

The directory check time is not a balance timestamp or realtime guarantee.
Balances and transaction lists are separate asynchronous observations; detail
views show their stream versions and projection positions without comparing
them as proof of freshness. Missing balance projections show **Balance not
observed**, never zero. Legacy missing customer links and product/reference
metadata are explicitly labeled unavailable/pending. Downstream errors are
shown and can be retried with Refresh; names and balances are not fabricated.

## Deposits and withdrawals

Select a customer by name and an account by its product/reference labels. Read
the account evidence, choose deposit or withdrawal, enter an amount and bank
business date, then review and confirm. The Accounts API is authoritative for
insufficient funds. A prior available-balance read does **not** make a
withdrawal concurrency-safe.

After acceptance, the Portal checks the transaction projection for the exact
returned transaction ID. That observation confirms only the selected
transaction in that read; projection position and stream version are distinct
watermarks, and neither proves the freshness of the balance read.

Writes use one idempotency key and keep their original body. A definitive
pre-execution validation response permits correction and a new reviewed
request. A network failure, timeout, conflict, or server error leaves the
outcome unresolved: the Portal does not automatically retry with a new key.
Reconcile the operation first; an explicit replay uses the same body and key.
Pending requests are kept in the current browser session storage, scoped to
the signed-in bank.

Accounts' specific HTTP 422 `The transaction exceeds available funds.`
response is a pre-execution withdrawal rejection. On the first attempt it
unlocks **Edit** so the amount can be corrected and reviewed; an arbitrary
422 or 409 does not. After any earlier unknown outcome (including a later
accepted replay awaiting observation), a rejection cannot unlock the request.
Keep that original body and key until its own result is reconciled.

Starting a new write removes older transaction/opening result controls.
Observation clears a pending request only when its captured operation, route,
body, accepted identity, and original key still match. EOD, period-close, and
statement observations are similarly tied to their saved request keys (and
statement account), not merely to the operation name. Older saved journeys
without a matching request key remain protected; an explicit unchanged replay
can recover the accepted identity/key association. Session expiry and switching
banks retain unresolved requests without displaying or replaying another
bank's request.

## Operations and Finance

Operations follows the on-screen sequence: record an EOD start, verify the
selected account’s Accruals input evidence, submit daily work, capitalize a
completed month when the server exposes the Development capability, check
Finance readiness, close, and issue a statement.

- Period selection uses the New York business calendar and completed-month
  dates. EOD has no business-date input: an accepted job or observed “Start
  recorded” audit fact does **not** establish that a day completed.
- The Portal checks the selected account’s opening snapshot and exact source
  event IDs before dispatch. This is scoped evidence, not tenant-wide readiness.
- Accepted/queued responses are not completion receipts. Finance readiness,
  closed-period reads, and statement lists/artifacts provide separate
  observations. An absent or stale read is unresolved, not proof of failure.
- The exact `periodId` returned by capitalization is reused for close. Close
  is enabled only when the latest Finance readiness read reports the required
  receipts, a fresh balanced trial balance, no in-flight journals, and an open
  period. The close handler independently rechecks prerequisites.
- Statement issuance retains its selected statement ID and polls the account’s
  Finance statement list. It does not create another statement ID or retry a
  write merely because the list is stale or delayed.

If month-end capability is absent, the Portal reports the limitation and does
not provide a local workaround. A capability flag never grants server
authorization.

## Statement review and historical demo data

Finance/Operations or Auditor users can find a customer, select an account,
choose an issued statement period, and choose a revision. The selected
revision’s immutable Finance artifact supplies its dates, signed movements,
currency, and opening/closing balances. Numeric zero is rendered as `$0.00`;
missing legacy balances are labeled unavailable, never converted to zero.
Finance’s statement balance is a deposit-liability ledger balance, not the
Accounts available balance.

Current Party and Accounts names/references are shown separately from the
immutable statement snapshot. When enabled, the prepared October 2026 synthetic
historical account and statement are separate from today’s onboarding and
account opening. The historical account can be looked up by its customer and
reference; its existence does not imply a current onboarding action.

IDs, request bodies, idempotency keys, source evidence, and projection
watermarks remain available in progressively disclosed technical details.
Selections are cleared when the signed-in bank/session identity changes.

## Role overview

Customer-service users can open **Customer/account lookup** from Tasks or
**Customer lookup** in the task navigation. They can search the signed-in bank's
Party directory and read its Accounts-by-Party list. The lookup is read-only:
account opening and the Transactions task remain Teller-only.

| Signed claim | Portal tasks |
| --- | --- |
| `teller` | Customer lookup, account opening, deposits, withdrawals |
| `customer-service` | Synthetic onboarding and read-only customer/account lookup; no account opening or transaction writes |
| `ops` | Product catalog, Operations and Finance tasks; may also perform teller tasks if the token carries that claim |
| `auditor` | Read-only statement review |

Authorization is enforced by the signed session and BFF. This table describes
the Portal experience, not a replacement for server-side authorization.
