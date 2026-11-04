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

## Learnings
