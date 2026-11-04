# Designer — History

## Project Context

- **Owner:** Brad Jolicoeur
- **Project:** Aspire-hosted, synthetic multi-tenant core-banking example (Wolverine, Marten/PostgreSQL, RabbitMQ, Keycloak, CritterWatch) with five bounded contexts and a staff demo portal (.NET BFF + React/TypeScript, `src/CoreBanking.Portal`).
- **Joined:** 2026-11-04 — added to redesign the portal experience.

## Core Context

- Portal audience: internal bank staff in two tenants (DemoBank, HarborCU), signing in through Keycloak.
- Round-2 demo journey: Onboard → Open/fund with ready-made published product → Post transactions → Run month-end → Review statement. Product preparation is an optional Operations detour.
- Current production portal still relies on manual ID entry. Planned party search, accounts-by-party, statement periods, all-status products and metadata are specified in `docs/plans/07-portal-read-models-and-operations-spec.md`; a mockup is not their implementation.

## Brad's UX Directives

- Favor task-based UI.
- Guide the user through the experience — the next step should always be obvious.
- Use dropdowns or lookups (e.g. product, customer, account) instead of typed IDs.
- Show names first; keep identifiers in the background.
- Keep the "behind the scenes" peek — it is a demo, and seeing the machinery is valuable.
- Iterate via mockups of a few flows before changing the real portal.

## Recent Updates

- **2026-11-04:** Built `docs/mockups/portal-ux/index.html` and README: offline, task-led dashboard and four clickable flows, names-first customer/product selection, review/confirm, carry-forward journey, explicit fixture role handoffs, isolated bank state and illustrative technical trace. Browser-tested at file://: all four flows, validation (including corrected HTML Unicode-regex pattern), keyboard wizard, failure/recovery, empty search/accounts/periods, publication and tenant isolation. Five screenshots saved under session `files/portal-ux-mockup/`. README separates existing allowlisted reads from proposed party/account/statement lookups and flags statement display/journal grouping and product-type metadata decisions. No production changes or commits.
- **2026-11-04 (round 2):** Applied all seven approved directions in place. Added Teller deposit/withdrawal review-confirm-refresh, insufficient-funds 422 rejection, $0 opening, optional catalog detour, presenter links to separate role fixture windows, and Operations five-step October close with review gates, prerequisites, running/succeeded/failed, stale-projection failure and same-step retry. Issuance creates a selectable fixture statement; September seeded account remains available. Customer balance presentation and illustrative paired GL evidence have separate views and explicit evidence limitations. README now documents exact existing write inputs/roles, new BFF allowlist work (deposit already exists; withdrawal/process routes do not), EOD metadata-only polling, all-day receipt/currency dependencies, deterministic capitalization period identity, Development gate, description-field gap, and Architect spec 07 alignment. Browser verified all flows including $500 → $600 → $525 → $525.03, actual $0 opening, tenant isolation, keyboard onboarding, empty states, optional publication, all role landing URLs, and 390px no-overflow layout. Sixteen PNGs saved under `/Users/brad/.copilot/session-state/19e8e273-ae9a-413a-a32f-53b71d173615/files/portal-ux-mockup/round2/`. JavaScript syntax and diff whitespace checks passed; no production edits or commits.

## Learnings

- HTML input patterns use Unicode-set regex semantics in current Chromium: use alternation for literal hyphens rather than an unescaped hyphen inside a character class.
- Finance artifacts already filter deposit-liability legs and negate them into signed movements. Never sum both GL legs, negate the existing movement again, or infer an opening/running/closing snapshot from current balance. Full balance statements need an explicit Finance artifact design; raw journal diagnostics remain Development-only/Operations.
- EOD records EndOfDayRunStarted and exposes metadata, not terminal lifecycle or a business-calendar advance. Accrual/close readiness must come from owned evidence reads; 202 is never completion. Close requires every applicable daily receipt plus matching capitalization identity and a fresh balanced Finance trial balance.
- Existing deposit/withdrawal contracts have no description field. Label fixture-only memos rather than silently inventing durable metadata.
- Independent browser profiles are needed for real role cookies. Offline target-blank windows have independent fixture state; integrated browser host intercepts popup links, so role landing URLs were additionally opened explicitly for validation.
