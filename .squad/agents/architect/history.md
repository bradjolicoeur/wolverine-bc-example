# Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.

## Core Context

Agent Architect initialized as Lead / Solution Architect.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings



## 2026-10-19 — Candidate domain proposals

- Produced three Critter Stack domain proposals (food delivery, cold-chain logistics, community theatre ticketing), each with explicit service-owned PostgreSQL/Marten boundaries, integration contracts, tenant flow, Aspire topology and concrete operational walkthroughs.
- Recommendation: multi-tenant food delivery best balances broad feature coverage and approachable bounded contexts; theatre ticketing is the clearer concurrency-focused alternate, while cold-chain logistics is a higher-complexity resilience sample.
- Verified against `https://wolverinefx.net/llms-full.txt`: `UseRabbitMq(...).AutoProvision()`, `MapWolverineEndpoints()`, Marten `.IntegrateWithWolverine()`, aggregate-handler / `[WriteAggregate]` workflow, Wolverine envelope tenant propagation (`Envelope.TenantId`, `IMessageBus.TenantId`, `IMessageContext.TenantId`), and CritterWatch-oriented broker/listener health signals. `AutoProvision()` is development-only.
- Wolverine docs identify broker-health probes and listener-health data for dashboards such as CritterWatch, but public source reviewed here did not establish CritterWatch package/license/hosting/bootstrap details or specific Marten dashboard capabilities; keep those as verify items rather than inventing setup APIs.
📌 Team update (2026-10-19T16:20:00-04:00): E0 walking skeleton completed and verified; next are E1 (database-per-tenant with a second tenant) and E11 (identity).
Convention: one Wolverine endpoint/handler per file with its request/response contracts and validators (Features/ folder); shared integration events stay in CoreBanking.Contracts.

📌 Team update (2026-10-19T20:58:07Z): E1 complete: HarborCU database-per-tenant isolation, validated issuer→tenant resolution, and pre-inbox ingress quarantine; two cold runs passed 48/48 with clean shutdown.


## 2026-10-19 — E7-S1 versioned inter-context contracts

- Added V1 command/event DTOs for party, product, account, accrual, period, and statement workflows, plus shared serialization options. New contracts carry tenant and correlation IDs and use UUID entity/source identifiers and `DateOnly` business dates where applicable.
- Kept existing `CoreBanking.Contracts.AccountOpened` identity, constructor and wire properties unchanged; established namespace/type-name versioning for new messages and recorded the migration policy in `.squad/decisions/inbox/architect-e7-contracts.md`.
- Added pure xUnit v3 compatibility tests for legacy AccountOpened wire shape, round-trip metadata, additive unknown-field evolution, and forbidden persistence/domain references. Documented current versus planned RabbitMQ topology, error queues, and idempotency keys; ticked only E7-S1.
- Validation: contracts tests passed (5/5); `dotnet build CoreBanking.slnx` passed with 0 warnings and 0 errors. No service source changes were needed.

📌 Team update (2026-10-20T10:40:00-04:00): Accepted contract-ownership directive: use per-BC contracts assemblies; events belong to their publishing context and commands to their consuming/handling context. This supersedes the shared CoreBanking.Contracts ownership convention. E11 is done; this refactor is next. — decided by Brad Jolicoeur
