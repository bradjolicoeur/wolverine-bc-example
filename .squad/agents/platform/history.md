# Project Context

- **Project:** wolverine-bc-example
- **Requested by:** Brad Jolicoeur
- **Created:** 2026-10-19
- **What:** Reference example of Wolverine (JasperFx "Critter Stack") in a .NET solution split into bounded contexts with SOA-style architecture.
- **Stack:** .NET, Wolverine (HTTP + messaging), RabbitMQ transport, Marten on PostgreSQL (document store + event sourcing), CritterWatch monitoring, .NET Aspire AppHost for one-command local run.
- **Must demonstrate:** HTTP endpoints, async messaging between contexts, multi-tenancy, event sourcing.
- **First deliverable:** three markdown proposals for candidate example domains.

## Core Context

Agent Platform initialized as Aspire/Infra Engineer.

## Recent Updates

📌 Team initialized on 2026-10-19

## Learnings


📌 Team update (2026-10-19T13:18:28-04:00): Three example-domain proposals now exist at `docs/proposals/`; the multi-tenant food-delivery proposal is recommended as the first implementation candidate.


Reference sample for CritterWatch/RabbitMQ/Marten/Aspire wiring: https://github.com/JasperFx/CritterStackSamples/tree/main/critterwatch/Fleet.RabbitMq; Wolverine LLM docs: https://wolverinefx.net/llms-full.txt

Core banking implementation plan at docs/plans/05-core-banking-implementation-plan.md — see your owned tasks.

Keycloak realm-per-tenant identity added to core banking (E11) — see docs/plans/05-core-banking-implementation-plan.md.

## 2026-10-19 — E0 Platform skeleton executed

- Created .NET 10 solution, central package pins, six projects (AppHost, ServiceDefaults, Contracts, Accounts.Api, Finance.Service, CritterWatchConsole), realm fixture, README and docs/validation/e0-platform-smoke.md. E0 infrastructure and relevant E11 bootstrap checkboxes updated; domain request-to-journal path remains Backend-owned.
- Validated live with Podman machine aspire-rosetta, no Docker CLI. Aspire 13.6.1 uses ASPIRE_CONTAINER_RUNTIME=podman (confirmed DCP --container-runtime podman). AspireUseCliBundle=true makes SDK dotnet run resolve CLI/DCP. PATH must include /opt/podman/bin.
- NuGet latest stable checked: Aspire 13.6.1, Wolverine 6.51.1, Marten 9.50.3; Keycloak preview hosting/authentication 13.6.1-preview.1.26506.6 compatible. CritterWatch 1.0.1 retained per official Fleet.RabbitMq sample. Explicit WolverineFx.RuntimeCompilation is now necessary: without it hosts compile but fail at runtime with missing IAssemblyGenerator. Pin transitive MessagePack 2.5.307 to avoid NU1902.
- Aspire automatically configures Keycloak TLS when a dev certificate exists, changing its endpoint/management interface to HTTPS. For deliberately local HTTP issuer, WithoutHttpsCertificate() (scoped ASPIRECERTIFICATES001 suppression) is necessary; KC_HOSTNAME alone does not select HTTP. Package default tag 26.6 ran Keycloak 26.6.4; explicitly pinned 26.6.4. Fixed localhost:18080 keeps discovery issuer, JWT iss and Authority identical.
- Give all child web hosts explicit Development launch profiles. Without them, Finance's /health was 404 (Development-only mapping) and Accounts returned 500 because HTTPS metadata was correctly required outside Development.
- No Keycloak persistent data volume: edited top-level realm exports apply at each clean start. Import skips existing realms; volume-backed imports are not reconciliation. All credential defaults are clearly disposable local values.
- Marten database-per-tenant mapping plus per-context Wolverine master initialization verified by querying live tables: mt_events and incoming/outgoing envelopes in both tenant DBs; envelope tables in both master DBs. Rabbit critterwatch/accounts/finance queues each had one consumer. Console HTTP and monitoring agent requests worked without JASPERFX__LICENSEKEY.
- Smoke evidence: all six main resources Running/Healthy, realm discovery 200, teller/auditor password tokens, finance client-credential token (aud may be list including default account), Accounts ping 401 anonymous / 200 valid / 401 tampered signature, CritterWatch root 200. Full detailed evidence is docs/validation/e0-platform-smoke.md; no tokens persisted. Final build zero warnings/errors.
- Handoff: Contracts intentionally empty. Backend implements OpenAccount/Finance journal handlers, explicit event publish routing, canonical issuer-to-tenant registry and route binding, role policies and verified message actors; Tester then adds automated negative JWT/tenant and durable-flow tests. No browser redirect flow is included.
Convention: one Wolverine endpoint/handler per file with its request/response contracts and validators (Features/ folder); shared integration events stay in CoreBanking.Contracts.

📌 Team update (2026-10-19T20:58:07Z): E1 complete: HarborCU database-per-tenant isolation, validated issuer→tenant resolution, and pre-inbox ingress quarantine; two cold runs passed 48/48 with clean shutdown.


📌 Team update (2026-10-19T18:05:00-04:00): E7 is complete. Durable tenant-scoped request idempotency, explicit inbox/outbox policy, bounded Marten serialization retries with PostgreSQL dead-letter replay, stable source_event_id, and allowlisted audit/username propagation are finalized; the coordinator verified two cold runs at 55/55 and no containers left.
