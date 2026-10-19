# Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.

## Core Context

Agent Tester initialized as QA Engineer.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings


📌 Team update (2026-10-19T13:18:28-04:00): Three example-domain proposals now exist at `docs/proposals/`; the multi-tenant food-delivery proposal is recommended as the first implementation candidate.


Core banking implementation plan at docs/plans/05-core-banking-implementation-plan.md — see your owned tasks.

Keycloak realm-per-tenant identity added to core banking (E11) — see docs/plans/05-core-banking-implementation-plan.md.


### 2026-10-19 — E0 Aspire test baseline
- Added `tests/CoreBanking.Tests` as a .NET 10/xUnit 2 Aspire.Hosting.Testing project. Central package pins validated by restore/build.
- Use `DistributedApplicationTestingBuilder` once per serialized collection; `GetConnectionStringAsync` returns `ValueTask<string?>` in Aspire.Hosting.Testing 13.6.1.
- Runtime realm loading keeps local-only fixture credentials out of source; query tenant `mt_events` via Npgsql using the app model's resolved DB connection to assert event actor metadata and journal event count/balance.
- Aspire full-stack tests must not run while another agent owns AppHost live validation. Build validation can run independently, but leave AppHost start/stop to the owner until handoff.
### 2026-10-19 — Final E0 validation (supersedes initial baseline status)
- Upgraded successfully to requested xUnit **v3 3.2.2** on .NET 10; `IAsyncLifetime` uses `ValueTask`. VSTest adapter 3.1.5 works. Full suite now **18 passed / 0 skipped / 0 failed**, about 20 seconds; full solution build **0 warnings / 0 errors**.
- Aspire.Hosting.Testing defaults `DcpPublisher:RandomizePorts=true`. With this AppHost's deliberate fixed Keycloak hostname/Authority, token acquisition works but API validation returns 401 unless the fixture passes `DcpPublisher:RandomizePorts=false`. Keep the suite serialized and do not overlap manual AppHost runs.
- Verified final event actor/subject/tenant/issuer/causation metadata and matching Accounts→Finance correlation with real databases; token bytes are absent. Finance pure tests reject imbalance and envelope identity/tenant mismatches.
- Backend released AppHost before test execution. Fixture cleanup verified with empty Podman container listing; scratch build/test logs removed. No license configured; CritterWatch HTTP shell returned 200. No source service files changed, no commits.
- E9 Aspire package/setup and license-free startup tasks checked. Alba, replay automation, second-tenant isolation, browser login, and expanded negative JWT coverage intentionally remain open; rationale/run command are in the test README.
### 2026-10-19 — Cold-start schema race follow-up
- Coordinator observed a fresh-start Finance `42P01` (`mt_events` missing) after the initial passing suite. Backend fixed both Marten registrations by explicitly registering their internal event type and applying all mapped tenant database changes on startup before Wolverine integration.
- Backend reports three consecutive fresh full-suite runs, each **18 passed / 0 skipped / 0 failed** (~19 seconds), build **0 warnings / 0 errors**, and no containers remaining between runs. Tester did not launch competing AppHosts.
- Kept the Finance polling assertion strict: no missing-schema exception suppression was added, so schema-startup regressions remain visible.
### 2026-10-19 — Endpoint feature refactor validation handoff
- Backend reports endpoint-per-file refactor completed with existing strict integration assertions unchanged; added eight authenticated invalid-open-account cases covering negative/fractional-cent amounts and malformed/null/unsupported currencies. Assertions require HTTP 400 ValidationProblemDetails, field errors, and unchanged event counts.
- Backend-reported full validation: **26 passed / 0 skipped / 0 failed** (~20 seconds), build **0 warnings / 0 errors**. All containers and service/DCP processes stopped and scratch files removed. Tester did not launch overlapping validation.
- Accounts endpoint types now live in `Features/OpenAccount.cs`, `Features/GetAccount.cs`, and `Features/Ping.cs`; Finance diagnostics lives in `Features/GetJournalDiagnostics.cs`. Success routes/JSON are unchanged.
Convention: one Wolverine endpoint/handler per file with its request/response contracts and validators (Features/ folder); shared integration events stay in CoreBanking.Contracts.
