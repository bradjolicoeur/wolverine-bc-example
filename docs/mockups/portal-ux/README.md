# Staff portal UX — clickable design preview

Open **[index.html](index.html)** directly (double-click, or open its `file://` URL). No server, build, packages, network, credentials or backend is needed. All CSS, JavaScript and fixtures are inline. This is a proposal, **not an implementation of new portal capabilities**. No production code was changed.

## Try the guided journey

1. **Onboard customer:** start on the task dashboard; enter Jane Doe and a DEMO- document, confirm synthetic-data requirements, review and submit. Required fields and document format are validated. A short loading state leads to an eligible-customer success screen.
2. **Prepare/choose product:** use the “Prepare a product first” CTA. Accept the explicitly simulated Operations handoff. Select Everyday Checking or Nest Egg Savings by name, rate, version and published status. Future Saver starts disabled as a draft; its expandable preview simulates drafting, defining terms and publishing. No product ID entry.
3. **Open & fund:** accept the Teller handoff. Jane and the selected product carry forward. Search another customer by name if desired. Set initial deposit and explicit business date, review the human-readable summary, then confirm. Initial funding uses `openingAmount` on account opening, **not a second deposit**.
4. **Review statement:** accept the Auditor handoff. The customer carries forward; choose their account and November 2026 from lists. The statement shows names, dates, movement and journal evidence; IDs/freshness are collapsed. October demonstrates a missing statement. November is a **separately seeded future closed-period fixture**, not a result of opening an account or a claim that month-end ran.

Use the dashboard cards independently, or continue through the journey stepper. Task completion, selections and fixtures are held in memory separately for DemoBank and HarborCU until reload. Reset clears the selected bank’s journey. The initial directory includes Jamie Doe (an existing statement account), Morgan Lee and Alex Rivera; onboarding Jane adds her to that directory. A created account replaces the previous journey account; this is intentionally a small demonstration, not an account-management app.

### States and accessibility to explore

- **Loading:** visible on onboarding, product publication, opening/funding and statement reads; outcomes are fixture-confirmed, not real projection evidence.
- **Empty:** unmatched customer-name search; Morgan/Alex’s no-account screen; October’s no-statement screen.
- **Error:** check “Simulate opening/funding validation failure” on the account review. No account is created; uncheck and confirm to recover. It represents a known validation rejection before execution, **not** an ambiguous timeout. Real uncertain writes must retain the exact payload and idempotency key and reconcile before retrying.
- **Keyboard:** native buttons/selects, labelled inputs, visible focus rings, wizard heading focus, announcement region, native modal role-handoff focus, Escape to close the trace. Search results are ordinary buttons (Tab/Enter), not an incomplete ARIA combobox. Reduced-motion preference disables spinner animation.
- **Behind the scenes:** toggle the header control at any step. Reads, writes, underlying commands, stored events, RabbitMQ routes, tenant and stream IDs are explicitly illustrative. The real browser calls `/bff/...`; the panel names the downstream `/api/...` contracts. It is not a trace viewer or monitoring API. On a narrow viewport the panel overlays the page; close/Escape returns focus to the toggle.

## Design principles

- **Tasks before bounded contexts:** verbs and outcomes drive navigation; context/contract details are optional.
- **Names first:** customer/product/account labels are readable; GUIDs sit in expandable Details or the technical panel.
- **No remembered identifiers:** selections and prior creation results carry forward; lookups replace freeform ID entry.
- **Guide, then confirm:** short onboarding steps, review before writes, explicit success, useful next action.
- **Honest role boundaries:** Teller → Operations → Teller → Auditor is not one real session. Cross-role navigation opens a fixture-session handoff modal; the real implementation requires a new authorized sign-in. No access tokens or privileges are simulated as real.
- **Honest evidence:** opening acceptance, balance confirmation, projection freshness and statement issuance are different things. Technical examples use real code symbols where available, but all outcomes and watermarks here are fixtures.

## Data/API gaps

Evidence: `src/CoreBanking.Portal/PortalHttp.cs` allowlist, `Portal/Program.cs` BFF mappings, current `ClientApp/src/App.tsx`, Party registration, Accounts opening/deposit endpoints, Products endpoints, and Finance `StatementArtifact` / `StatementJournalLine`. API names below refer to **downstream** routes; proposed capabilities would also require deliberate BFF authorization/allowlist changes. Suggested read shapes are not approved API contracts.

| Mockup lookup / presentation | Existing allowlisted support today | Gap / needed read capability |
|---|---|---|
| Customer name search + secondary document info | **No.** `GET /api/tenants/{tenant}/parties/{partyId}/onboarding` reads known-ID status, not a name directory. Registration returns IDs, not a searchable collection. | **NEW** tenant-scoped eligible-party search with display name and minimal synthetic secondary info. Define query, paging and role policy. |
| Newly onboarded customer preselected | **Yes, partially.** POST registration returns `partyId` / `onboardingCaseId`; known-ID onboarding status is allowlisted. | Retain submitted display name with creation response in session; this is not server-side search/history. Eligibility must be read, not inferred from POST. |
| Published products by business date | **Yes.** `GET /api/tenants/{tenant}/products?asOf=yyyy-MM-dd`; published summary has name, ID, version, terms. Known product detail also exists. | No new read needed for published name/rate/currency/version; inspect effective terms. **Checking/Savings type and friendly product code are not current fields**; require metadata/product decision if retained. |
| Draft product cards / all-status catalog | **No collection.** Known-ID product detail exists; draft/define/publish writes are allowlisted. | **NEW** all-status product list, or show only drafts observed in the current session. Future Saver here is a fixture, not evidence that the published catalog returns drafts. |
| Accounts by customer, product name and friendly suffix | **No collection.** Known `GET /api/accounts/{accountId}`, `/balance`, `/transactions` exist. | **NEW** tenant-scoped accounts-by-party read with safe display labels. Product/customer name joins and display reference policy need definition. Suffixes here are decorative, not issued account numbers. |
| Newly opened account preselected | **Yes, partially.** POST account returns ID; detail/balance/transaction reads are allowlisted. | Can retain customer/product display labels from opening in the current session. Real balances remain authoritative. No new read needed for session navigation only. |
| Available statement periods by account | **No.** No statement collection or account-to-statement index in the allowlist. | **NEW** statements-by-account read listing period, statement ID, revision and freshness where supported; no ID guessing/scanning. |
| Read a selected statement | **Yes, with known IDs.** `GET /api/finance/accounts/{accountId}/statements/{statementId}`. | No new artifact read needed. Customer/product names require the above joins; Finance returns journal lines with `businessDate`, `account`, `amount`, currency and source references, not a running-balance transaction list. Grouping paired journal legs into customer movements requires an explicit presentation/read-model decision. |
| Tenant and authorized staff role | **Yes.** Existing `/bff/session` derives validated tenant/role, not a caller-selected tenant. | This prototype’s bank picker changes isolated fixtures only. A real bank/session change must go through the correct issuer/sign-in, clearing previous-bank session data. |
| Technical events/messages and stream trace | **Not a live allowlisted trace API.** Some known reads return positions/status/IDs. | Keep static contract explanations and observed returned IDs. Live RabbitMQ/stream telemetry would be a separate authorized observability scope, not implied by this panel. |

No APIs, production UI, identity policies, Finance commands or tests are implemented by this deliverable. The product preview exposes the existing draft/terms/publish concept, not full production term editing. Future-dated availability is illustrative; changing the business date does not run a real effective-date filter.

## Questions for Brad

1. Should the default demo use a ready-made published product, with product preparation as an optional Operations detour?
2. Prefer explicit role handoff pauses as shown, or a presenter overview that links to separate role-authenticated windows? The production UI cannot elevate roles.
3. Which secondary customer details help staff disambiguate names: synthetic document reference, locality, or a masked reference?
4. Should a new account be allowed with zero initial funding, as the API permits, or should the demo encourage a $500 example?
5. For statements, is the goal a readable customer statement, Finance journal evidence, or both? Do we want a seeded historical account for this step, or extend the demo to a separate month-end/issuance journey?
6. Are product type labels and short account references worth adding as real metadata? How much technical detail belongs in the side panel by default?
7. Can we prioritize party search, accounts-by-party and statement-period reads before implementing this UX in the real portal?

## Browser verification and screenshots

The file is intended to be exercised at `file://`, including all four flows, validation, an empty lookup, failure/recovery and tenant isolation. Screenshots from the browser walkthrough are saved outside the repository in:

`/Users/brad/.copilot/session-state/19e8e273-ae9a-413a-a32f-53b71d173615/files/portal-ux-mockup/`

- `01-dashboard.png`
- `02-onboarding-review.png`
- `03-account-review-and-trace.png`
- `04-funding-error.png`
- `05-statement.png`
