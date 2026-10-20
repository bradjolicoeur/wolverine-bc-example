# Project Context

- **Project:** wolverine-bc-example
- **Created:** 2026-10-19

## Core Context

Agent Fact Checker initialized and ready for work.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings

Initial setup complete.


## 2026-10-19 — CritterWatch proposal verification

- For monitored Wolverine services, use the `Wolverine.CritterWatch` package and the two-URI `AddCritterWatchMonitoring(consoleQueueUri, serviceQueueUri)` API; set `EnableEventStoreExplorer = true` when event-store inspection is wanted. First queue is the shared console control/telemetry queue, second is that service's own queue.
- The standalone Marten/PostgreSQL console uses `CritterWatch` + `WolverineFx.RabbitMQ`, `builder.AddCritterWatch(...)`, and `app.UseCritterWatch()`. It owns a separate console database. In Aspire it is an ordinary referenced project with PostgreSQL/RabbitMQ references, not a special CritterWatch resource API.
- Read-only monitoring is free; administrative operations and MCP require a commercial license. In the sample, license-key propagation to child project resources is optional; services still register without it, but paid operations are gated.
- Configure Marten document tenancy and event tenancy separately: document `MultiTenanted()` / `AllDocumentsAreMultiTenanted()`; event `Events.TenancyStyle = TenancyStyle.Conjoined`.
- Wolverine RabbitMQ defaults to a native DLX, while the JasperFx Fleet sample disables native dead-lettering and uses `.MoveToErrorQueue()`; distinguish the default from that sample policy.
- Check the sample's package central props and NuGet listings rather than trusting its stale top-level sample README paragraph about local prerelease feeds: current sample props and NuGet show CritterWatch 1.0.1.
- Leave scheduled-delivery durability/cancellation and financial account-level concurrency version-specific until pinned implementation code/tests exist.


📌 Team update (2026-10-19T18:05:00-04:00): E7 added versioned CoreBanking.Contracts.V1 contracts while preserving the root AccountOpened wire shape; architecture messaging docs and five contract tests are in place. Coordinator verification: zero-warning build, contract tests 5/5, and two cold runs 55/55.

📌 Team update (2026-10-20T10:40:00-04:00): Accepted contract-ownership directive: use per-BC contracts assemblies; events belong to their publishing context and commands to their consuming/handling context. This supersedes the shared CoreBanking.Contracts ownership convention. E11 is done; this refactor is next. — decided by Brad Jolicoeur

📌 Team update (2026-10-20T12:15:00-04:00): E2 is complete: Party onboarding and synthetic KYC, async eligibility projection, Accounts fail-closed opening, tenant/provenance protections, and deterministic Aspire fixtures are verified. Acceptance: build 0 warnings/errors, contracts 53/53, two cold runs 127/127. Next: E3 (Product Catalog and immutable versions).
