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

## 2026-10-20 — E11 identity and broker fixtures

- Published docs/validation/e11-identity.md fixture contract early for Backend/Tester: both banks' five human roles, customer1/customer2 stable party_id ownership attributes, service clients/roles, exact audiences, wrong-audience and 1-second signed negative clients. Existing client/user credentials preserved.
- Added public core-banking-browser client with mandatory authorization-code S256 PKCE and localhost:18084/callback; reusable stdlib Python browser-login.py helper in AppHost/scripts performs callback exchange and actual Accounts JWT validation without saving tokens. Integrated browser form sign-in + PKCE callback + /ping200 succeeded for both realms. Internal Host keycloak:8080 discovery still emits exact public localhost:18080 issuer. Containerized APIs not verified.
- Chose broker-validated native AMQP UserId after evaluating RabbitMQ validated-user-id, Aspire RabbitMQ hosting, and Wolverine IRabbitMqEnvelopeMapper docs. JWT envelope proof rejected because expiring bearer secrets would be durable/outbox-persisted. AppHost hashes definitions at runtime, imports accounts-service/finance-service/critterwatch and guest management administrator, exposes separate Aspire connection resources and per-host BrokerUserId. Services have empty tags; no impersonator anywhere.
- Real AMQP low-level probe verified accounts-service UserId delivered unchanged and finance-service + guest spoofing accounts-service rejected with 406 PRECONDITION_FAILED. Distinct users have shared local / vhost .* provisioning permissions; not per-bank queue ACLs. Backend implements pre-inbox property checking, actor policies, and suite.
- Important pitfalls: definitions bootstrap suppresses Rabbit default admin creation, so explicitly include guest with administrator tag; this tag does NOT permit user_id impersonation. New explicit Keycloak default client scopes must include basic (besides profile/email) to preserve sub for non-openid requests. KC_HOSTNAME+WithoutHttpsCertificate keep browser/internal discovery issuer aligned.
- Initial solution build and final owned AppHost build zero warnings/errors; shared Backend source changes temporarily broke full-solution compile during final fixture handoff, reported with specific namespace failures. No runtime tests run by Platform. All Platform-owned processes stopped, podman ps empty, 18080/18084 listeners absent; runtime-free marker written. All probe files/venv removed. E11-S1 real-browser checkbox completed; full issuer/expiry/negative-test checklist remains for Backend/Tester evidence.

- Final coordinated validation completed after Backend namespace fixes: `PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet build CoreBanking.slnx --nologo -v quiet` succeeded with **0 warnings, 0 errors**. Backend confirmed the same build and has taken the runtime slot for final suite runs. Platform will not restart runtime.

- E11 cold-suite follow-up: Backend's strict per-realm claim-mismatch test exposed that original mismatched/unknown clients existed only in Demo Bank. At Backend request, added symmetric HarborCU core-banking-mismatched (tenant_id=demobank) and core-banking-unknown (tenant_id=unknown-bank), copying original role/audience shapes. Static JSON/mapper checks and git diff --check pass. Updated README and fixture contract; live import is explicitly pending Backend's next cold suite. No runtime launched or AppHost touched during Backend's lock.

- Backend final verification reported complete: full suite **102/102 twice cold**, zero failures/skips; contract tests **5/5**; solution build **0 warnings/errors**. Symmetric HarborCU signed negative clients were live-imported and exercised by the full suite. Backend reports podman ps -a empty, ports free, busy marker removed. This supersedes the follow-up's pending-live-verification status.

### 2026-10-20 — E2 Party hosting and fixtures
- Added party-api on fixed 18085 after Backend's standalone Party build passed; wired party-master, party-demobank/party-harborcu, broker/Keycloak/CritterWatch readiness and explicit tenant registry environment. Added Party/DemoFixtures solution entries at Backend's request.
- Added party-service broker connection and Aspire secret parameter with public local-only default; existing hashed definitions and shared-vhost fixture permissions apply unchanged.
- Aligned customer1/customer2 ownership GUID claims to deterministic synthetic Party fixtures and enforce exact alignment in BankRealmFixtures. Existing teller/customer-service roles already suffice.
- AppHost and full solution builds: 0 warnings/errors. Tenant/realm-focused tests: 5 passed. Initial concurrent PartyProbe compile issue was resolved by Tester before rerun.
- Live Podman smoke found Party missing Development launch settings; Backend fixed profile. Clean restart proved Party/Accounts/Finance/CritterWatch health 200, both Keycloak realm imports, Party tenant/master schemas, party-service identity, and Party/Accounts eligibility monitoring consumers. Teller registration returned 201 and onboarding projected Eligible/SYNTHETIC_APPROVED version 2 position 4.
- Stopped owned AppHost via Aspire; no containers or 18080/18085 listeners remained. Removed runtime log, published platform-e2-runtime-free and deleted busy marker. Tester owns subsequent full eligibility-to-account E2 validation. Evidence in docs/validation/e2-party.md Platform section; decisions in platform-e2.md. No commits.


## 2026-10-20 — E3 Product Catalog hosting

- Added Products AppHost project/resource on HTTP 18086, with `products-master`, `products-demobank`, and `products-harborcu`; extended the shared tenant database context and configuration, and verified the Products Development launch profile.
- Added Aspire-secret `rabbitmq-products-password` (`products-rabbit-local-only` disposable default), connection resource, and `products-service` in generated RabbitMQ definitions. Shared `BankBrokerFixtures` creates salted password hashes. AppHost waits for Products databases, RabbitMQ, Keycloak, and CritterWatch. Products received tenant mappings without unrelated service-client secrets.
- E3 requests reused existing `ops` role and `ops1`/`ops2` users in the two realm fixtures; startup validation now explicitly checks these enabled product-manager identities. No new realm role/user or implicit product seeding was added. Accounts' native `products-service` allowlist and `accounts.product-catalog` consumer were implemented by Backend.
- README run/port/database/Rabbit identity details and `docs/validation/e3-products.md` Platform evidence updated.
- AppHost/full solution build: 0 warnings, 0 errors. Focused tenant/realm tests: 11/11. Live Podman smoke returned 200 for Accounts 18081, Finance 18082, CritterWatch 18083, Party 18085, and Products 18086; both realm discovery endpoints returned 200 and Keycloak logged both realm imports. Products tenant and master DB schemas were present; products, accounts.product-catalog, and critterwatch queues each had one consumer; products-service had no management tags. All resources were stopped via Aspire; Podman empty and ports 18080-18086/15888 clear. Runtime-free marker published. No commit.
