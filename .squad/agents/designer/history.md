# Designer — History

## Project Context

- **Owner:** Brad Jolicoeur
- **Project:** Aspire-hosted, synthetic multi-tenant core-banking example (Wolverine, Marten/PostgreSQL, RabbitMQ, Keycloak, CritterWatch) with five bounded contexts and a staff demo portal (.NET BFF + React/TypeScript, `src/CoreBanking.Portal`).
- **Joined:** 2026-11-04 — added to redesign the portal experience.

## Core Context

- Portal audience: internal bank staff in two tenants (DemoBank, HarborCU), signing in through Keycloak.
- Demo journey: Onboard customer → Prepare product → Open/fund account → Statement.
- Current portal (commit `f768cdc`) works end to end but relies on manual ID entry and shows identifiers too prominently.
- Available list data today: products (`GET /api/tenants/{tenant}/products?asOf=yyyy-MM-dd`). Party, account and statement lists do not exist yet and must be requested from Architect/Backend.

## Brad's UX Directives

- Favor task-based UI.
- Guide the user through the experience — the next step should always be obvious.
- Use dropdowns or lookups (e.g. product, customer, account) instead of typed IDs.
- Show names first; keep identifiers in the background.
- Keep the "behind the scenes" peek — it is a demo, and seeing the machinery is valuable.
- Iterate via mockups of a few flows before changing the real portal.

## Recent Updates

- **2026-11-04:** Built `docs/mockups/portal-ux/index.html` and README: offline, task-led dashboard and four clickable flows, names-first customer/product selection, review/confirm, carry-forward journey, explicit fixture role handoffs, isolated bank state and illustrative technical trace. Browser-tested at file://: all four flows, validation (including corrected HTML Unicode-regex pattern), keyboard wizard, failure/recovery, empty search/accounts/periods, publication and tenant isolation. Five screenshots saved under session `files/portal-ux-mockup/`. README separates existing allowlisted reads from proposed party/account/statement lookups and flags statement display/journal grouping and product-type metadata decisions. No production changes or commits.

## Learnings

- HTML input patterns use Unicode-set regex semantics in current Chromium: use alternation for literal hyphens rather than an unescaped hyphen inside a character class.
- Finance artifacts contain paired journal lines, not a customer transaction/running-balance statement. Names, grouping and friendly movement descriptions require an explicit presentation/read-model decision; never sum both legs into a customer balance.
