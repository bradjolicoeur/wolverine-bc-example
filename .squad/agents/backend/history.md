# Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.

## Core Context

Agent Backend initialized as Wolverine/Marten Developer.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings


📌 Team update (2026-10-19T13:18:28-04:00): Three example-domain proposals now exist at `docs/proposals/`; the multi-tenant food-delivery proposal is recommended as the first implementation candidate.


Reference sample for CritterWatch/RabbitMQ/Marten/Aspire wiring: https://github.com/JasperFx/CritterStackSamples/tree/main/critterwatch/Fleet.RabbitMq; Wolverine LLM docs: https://wolverinefx.net/llms-full.txt

Core banking implementation plan at docs/plans/05-core-banking-implementation-plan.md — see your owned tasks.

Keycloak realm-per-tenant identity added to core banking (E11) — see docs/plans/05-core-banking-implementation-plan.md.
