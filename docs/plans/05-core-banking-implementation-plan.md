# Core Banking Example — Implementation Plan

**Source:** [Proposal 05 — Multi-tenant core banking system of record](../proposals/05-core-banking.md)  
**Status:** E0–E11 implementation epic checklists and E9-S1 are complete for Brad's accepted synthetic teaching-example scope. E13 records the current Release verification: **369/369** CoreBanking tests, **64/64** contracts, **124/124** CI fast-selector tests, **44/44** production HTTP cases across all five contexts, and a Release build with **0 errors** (17 existing NU1507 warnings); see the [E13 compatibility and package evidence](../validation/e13-package-upgrade.md) and [post-E17 regression record](../validation/e9-domain-tests.md#authorized-cleanup-and-completed-accumulated-regression--2026-11-01). E14 separately records a successful default-configuration build and **14/14** targeted tests. Of the original **28** aggregate checks, **26 are supported and 2 exhaustive identity-matrix checks remain explicitly unverified**. Concurrent available-funds safety has not been demonstrated and is an accepted example limitation, not part of that denominator. This is not a claim of universal production, visual banking-UI, or GitHub Actions validation.

**Target:** A synthetic, local-only bank core demonstrating Wolverine, Marten, RabbitMQ, CritterWatch and .NET Aspire.

## Goals

- Build a runnable, service-oriented core-banking system of record for fictional banks: Party & Onboarding, Product Catalog, Deposit Accounts, Interest & Fees, and General Ledger & Statements.
- Demonstrate HTTP endpoints, cross-context RabbitMQ messaging, tenant isolation with database-per-bank, and Marten event sourcing.
- Authenticate demo users with local Keycloak realms mapped one-to-one to bank tenants; enforce roles at HTTP and message-handler boundaries and retain actor provenance in event metadata.
- Preserve auditable customer/account/product/period histories; support product version snapshots and balance-as-of queries.
- Demonstrate end-of-day accrual and month-end capitalization/close as restartable, idempotent workflows.
- Deliver an Aspire AppHost that starts the demo dependencies, services and dedicated CritterWatch console through one local entry command.
- Teach correct local atomicity and eventual consistency: durable Wolverine inbox/outbox per service, no shared business database or distributed transaction.

## Scope and non-goals

**In scope:** fictional deposits and account lifecycle; synthetic KYC decision; effective-dated product terms; simulated transaction posting, holds, interest, fees and GL; read models/statements; demo tenants; retry/error queues; event replay and testable batch processing.

**Out of scope:** actual banking/payment rails, real customer/PII, production KYC/AML or sanctions services, real interest/legal accounting advice, card data, production-grade identity lifecycle/compliance, multi-region HA, operational tenant self-service, currency conversion, and claims of regulatory compliance. Local demo authentication and authorization are in scope; all fixtures and deterministic decisions must be visibly synthetic.

## Assumptions and constraints

- Proposal 05 remains the architecture source of truth: five bounded contexts, with one database per context per bank tenant. Provision every business database before Marten's static tenant mappings are registered. Use one PostgreSQL server locally and start with one fictional bank.
- **Contract ownership (supersedes the original shared `CoreBanking.Contracts` convention):** events live in the publishing BC's `CoreBanking.<BC>.Contracts` assembly; commands live in the consuming/handling BC's assembly. Use Party, Products, Accounts, Accruals and Finance from proposal 05 (Finance includes statements). `CoreBanking.Contracts.Abstractions` contains only serialization policy and a metadata interface, never messages. No service references another service's persistence/domain project; no contracts assembly references another BC's contracts.
- Every Wolverine service uses `Durability.Mode = DurabilityMode.Balanced`, `Policies.AutoApplyTransactions()`, Marten `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = ...)`, `AddResourceSetupOnStartup()`, and durable inbox/outbox. The master connection is a per-service coordination database shared by replicas of that service; startup setup initializes Wolverine storage across its configured tenant databases. `AutoProvision()` is Development-only. Set unique `ServiceName`, shared CritterWatch control queue URI, and service-specific queue URI.
- For this project, follow Fleet.RabbitMq by disabling Rabbit-native DLX and using Wolverine error queues; validate the policy against the selected endpoint durability modes and pinned transport configuration. This is a deliberate application choice, not a universal DLX limitation.
- CritterWatch uses `Wolverine.CritterWatch` 1.1.1 in monitored services; a distinct `CoreBanking.CritterWatchConsole` uses `CritterWatch` 1.1.1 and `WolverineFx.RabbitMQ` 6.56.0, its own PostgreSQL database, shared control queue and `app.UseCritterWatch()`. The E13 package/runtime evidence verifies this with the Wolverine 6.56.0 / Marten 9.57.0 baseline; this is the exercised compatible set, not a rule forbidding newer Wolverine versions. Set `EnableEventStoreExplorer` where appropriate. `JASPERFX__LICENSEKEY` is optional and only for licensed operator actions; never commit it.
- Aspire uses verified `AddPostgres()`, `AddDatabase()`, `AddRabbitMQ()`, `WithReference()` and `WaitFor()` patterns for PostgreSQL, RabbitMQ, console and service projects. Aspire resources supply connections but do not create Marten tenant-to-database mappings. No dedicated CritterWatch resource API is assumed.
- Tests use synthetic identities, accounts, and amounts only. A fail switch is Development/test-only.
- Aspire hosts local Keycloak with imported, development-only bank realm JSON. A configured allowlist maps exact validated token issuer URLs to provisioned bank TenantIds; issuer, route/claim tenant, Wolverine envelope and Marten tenant must match. No arbitrary issuer discovery.
- Use bank realm roles `customer`, `teller`, `customer-service`, `ops`, and `auditor`; sensitive authorization is enforced in HTTP endpoints and message handlers. A platform-admin realm is optional and never implicitly grants bank access.
- Wolverine relays username and only explicitly allowlisted audit headers; these are context, not proof of human identity. Rabbit publisher credentials/permissions establish the trusted service boundary, and consumers authorize the publisher/service plus canonical tenant. Stronger user-delegation proof is not implemented or required for the accepted sample. Service-originated EOD/scheduled work uses narrowly scoped tenant client credentials. Record actor/issuer/tenant/correlation/causation metadata on relevant events, never bearer tokens.
- **Code convention:** one HTTP endpoint/message handler per file; colocate its request/response contracts, validators and small endpoint-specific types with the handler (vertical slices). Keep shared domain aggregates/events in domain files, cross-context integration DTOs in their owning `CoreBanking.<BC>.Contracts` assembly (publisher owns events; handler owns commands), and `Program.cs` composition-only. Prefer Wolverine's built-in `Before`/`Validate` convention for endpoint input validation.

## Pinned-version checklist (resolve before E0 exits)

| Component | Pin/check |
|---|---|
| .NET SDK | `global.json` pins .NET SDK `10.0.401` with `latestFeature` roll-forward. E12/E13 recorded successful local build/start/test execution on this SDK line. This verifies the selected baseline, not every supported SDK/runtime combination. |
| Wolverine core / WolverineFx.RabbitMQ | All direct WolverineFx packages are pinned at **6.56.0**. E13 resolved and exercised the coherent CritterWatch 1.1.1 baseline; the package's published nuspec declares this Wolverine line. This is not a claim that Wolverine 6.61.0 or later is prohibited; newer versions were not separately verified. |
| Wolverine.Http | **6.56.0**, aligned with the Wolverine family. `MapWolverineEndpoints()`, endpoint discovery, authorization, HTTP and tracked-session paths compile and are exercised by the current tests and recorded HTTP walkthroughs. |
| Marten | **9.57.0**. Multi-tenant mappings, timestamp replay, stream writes, async daemon, and `ProjectionLifecycle.Async` are used by the source and exercised by the E6/E13 tests and runtime evidence; see [E15 gate reconciliation](../validation/e15-compatibility-gates.md). |
| Aspire | AppHost, PostgreSQL, RabbitMQ, and testing packages are **13.6.1**. The project uses the cited resource/reference/wait APIs; E12/E13 record clean local AppHost startup and `Aspire.Hosting.Testing` fixture execution. |
| Keycloak / Aspire integration | `Aspire.Hosting.Keycloak` and `Aspire.Keycloak.Authentication` remain **13.6.1-preview.1.26506.6**; the preview status is explicit, not treated as stable. The AppHost pins Keycloak image **26.6.4**. E0/E11 verified the selected runtime, issuer alignment, and actual browser PKCE login for both realms. Containerized API backchannel routing and a future stable-package migration remain unverified. |
| CritterWatch service package | `Wolverine.CritterWatch` **1.1.1** in monitored services. E13 resolved package metadata/runtime graphs and verified alignment with Wolverine 6.56.0 / Marten 9.57.0. |
| CritterWatch console | `CritterWatch` **1.1.1** and `WolverineFx.RabbitMQ` **6.56.0**. E13 verifies the selected service/console dependency graph and local read-only monitoring without a license key. |
| Testing | Direct pins: Alba **8.5.3**, `Aspire.Hosting.Testing` **13.6.1**, Microsoft.NET.Test.Sdk **17.14.1**, xunit.v3 **3.2.2**, and xunit.runner.visualstudio **3.1.5**. The package IDs, fixture model and current test APIs compile and pass in E13/E14. Testcontainers is not used. |

The pinned package/API gate is resolved for the exercised baseline; see [E15 compatibility gates](../validation/e15-compatibility-gates.md) for the claim-by-claim evidence and accepted boundaries. No newer-package compatibility or production topology is implied.

## Delivery approach

### Walking skeleton first

Ship a thin but end-to-end path before building all capabilities: AppHost starts PostgreSQL, RabbitMQ and Keycloak with one imported demo bank realm; launch one authenticated Accounts service and the CritterWatch console; receive a synthetic `OpenAccount` request over authorized Wolverine HTTP; append `AccountOpened` with actor audit metadata in the account tenant database; publish `AccountOpened` through durable outbox with validated tenant/actor context; Finance consumes it once and appends a balanced initial GL journal; CritterWatch shows the service and event stream without exposing tokens. The first slice uses one synthetic bank, one product fixture, and no real KYC or scheduled batch. The walking skeleton proves hosting, tenant routing, authorization, durable messaging, event store, monitoring and tests together.

After it runs reliably, add the remaining Party and Product slices, then enrich Accounts and Finance, then batch processing and close/reporting. Keep each epic deployable/testable behind contracts; add second bank tenant only after the first tenant flow is automated.

### Roadmap and dependencies

```mermaid
flowchart TD
  E0[E0: Solution, Aspire, ServiceDefaults, CritterWatchConsole, Keycloak]
  E7[E7: Contracts, durability, error policy]
  E1[E1: Tenant DB provisioning and issuer-to-tenant resolution]
  E11[E11: Identity, access policies, actor audit]
  WS[Walking skeleton: Accounts to Finance]
  E2[E2: Party and onboarding]
  E3[E3: Product Catalog]
  E4[E4: Deposit Accounts]
  E5[E5: Interest, fees, EOD and month-end]
  E6[E6: General Ledger, statements and as-of reporting]
  E9[E9: Testing strategy and CI]
  E8[E8: Observability and CritterWatch demo]
  E10[E10: Documentation and demo scripts]
  E0 --> E7
  E0 --> E1
  E1 --> E11
  E7 --> E11
  E11 --> WS
  E11 --> E2
  E11 --> E3
  E7 --> WS
  E2 --> E4
  E3 --> E4
  E4 --> E5
  E4 --> E6
  E5 --> E6
  E7 --> E9
  E6 --> E9
  E6 --> E8
  E8 --> E10
  E9 --> E10
```

**Dependency notes:** E0 enables the host graph, console and local Keycloak. E7 is minimal in the walking skeleton and expanded before multiple consumers. E1 provisions tenant DB mappings; E11 depends on E1 and E7 and provides the allowlisted realm-to-tenant identity contract plus consumer-verifiable message identity. The walking skeleton starts only after E11 supplies its demo client identity and endpoint/handler policy; E2/E3 can proceed in parallel after E11. E4 requires the skeleton plus Party eligibility and Product terms (initial fixtures may unblock the first slice). E5 and E6 share account transaction facts and can be developed in parallel after E4, but period close depends on both accrual completion and GL validation. E9 spans all phases; its final gate follows E6. E8 starts with skeleton health, then completes after workflows exist. E10 can draft early but final scripts/docs depend on E8.

## Epics, stories, and tasks

Owners below are suggested team roles: **Architect**, **Backend**, **Platform**, **Tester**, **Docs**. T-shirt sizes: **S** small, **M** medium, **L** large, **XL** epic-sized. Each task inherits its story's owner and size unless reassigned.

### E0 — Solution, Aspire foundation, ServiceDefaults, CritterWatchConsole

**E0-S1 — Walking-skeleton solution.** *As a developer, I want a runnable AppHost with Accounts and Finance so that I can verify the full request-to-journal path early.* **Owner:** Platform · **Size:** L

Acceptance criteria:
- Given Docker/Podman-compatible runtime and pinned SDK, when I run `dotnet run --project src/CoreBanking.AppHost`, PostgreSQL, RabbitMQ, Keycloak with imported demo realms, Accounts, Finance and CritterWatchConsole start with readiness dependencies. Keycloak APIs are source-verified; preview compatibility and issuer/browser address alignment remain test gates.
- Given an authorized demo `teller` request with a valid bank-realm token, when the happy path completes, Accounts persists an actor-attributed event and Finance records one balanced initial journal; tenant and service databases are distinct. An invalid role or tenant is rejected before writes.
- When I omit a CritterWatch license key, read-only monitoring and application startup still work. Seeded users/credentials are disposable local-only identities.

Tasks:
- [x] Create `CoreBanking.slnx`, `Directory.Packages.props`, `global.json`, `src/CoreBanking.AppHost`, `src/CoreBanking.ServiceDefaults`, `src/CoreBanking.Accounts.Service`, and `src/CoreBanking.Finance.Service` with selected SDK/packages; build and live startup verified.
- [x] Add `Aspire.Hosting.PostgreSQL` and `Aspire.Hosting.RabbitMQ`; define `AddPostgres()`, `AddRabbitMQ()`, service references and `WaitFor()` in `CoreBanking.AppHost/Program.cs`.
- [x] Pin `Aspire.Hosting.Keycloak` and `Aspire.Keycloak.Authentication` to `13.6.1-preview.1.26506.6` after checking compatibility; configure `builder.AddKeycloak("keycloak", port: 18080, adminUsername: ..., adminPassword: ...).WithoutHttpsCertificate().WithRealmImport("../../realms")` with secret Aspire parameters. Use disposable data (no volume) for repeatable fixture imports. See [AddKeycloak source](https://github.com/microsoft/aspire/blob/main/src/Aspire.Hosting.Keycloak/KeycloakResourceBuilderExtensions.cs).
- [x] Record `quay.io/keycloak/keycloak:26.6` as the verified Aspire package default (runtime reports 26.6.4; explicitly pinned to `26.6.4` in AppHost) ([image tag source](https://github.com/microsoft/aspire/blob/main/src/Aspire.Hosting.Keycloak/KeycloakContainerImageTags.cs)), then verify image resolved by pinned package; HTTPS is conditional on TLS setup.
- [x] Add client authentication package to consuming services and register the uniquely named demo-realm scheme. Aspire/package compatibility and discovery/token/API issuer alignment verified live; browser callbacks are outside this slice.
- [x] Add `AddDatabase()` resources for Accounts/Finance tenant DBs, each service's Wolverine master DB, and CritterWatchConsole's own DB; keep business, master and console references distinct. Aspire does not create Marten tenant mappings.
- [x] Wire `MapWolverineEndpoints()` in `CoreBanking.Accounts.Service/Program.cs` and authenticated `/ping`; Backend subsequently added the versioned `CoreBanking.Accounts.Contracts.AccountOpened` (wire alias `CoreBanking.Contracts.AccountOpened`) integration DTO and authorized banking endpoints.
- [x] Implement one dev-only account-opening endpoint/handler and a Finance consumer. **Backend:** authorized `POST /api/accounts`, tenant-scoped GET, actor-attributed `DepositAccount` stream, durable `accounts.events` → `finance.account-opened` integration and one balanced `GLJournalTransaction` per account verified live; see `docs/validation/e0-backend-slice.md`.
- [x] Configure initial services with `IntegrateWithWolverine(x => x.MainDatabaseConnectionString = masterConnectionString)` and `AddResourceSetupOnStartup()`; verify message storage initializes in every mapped tenant database.
- [x] Run AppHost manually and capture startup/readiness evidence before adding remaining services. See `docs/validation/e0-platform-smoke.md` (Podman, imported realm, password grant, ping 401/200, CritterWatch 200, all resources healthy).

**E0-S2 — CritterWatch console host.** *As an operator, I want a local read-only CritterWatch console so that I can inspect the running service/event-store workflow.* **Owner:** Platform · **Size:** M

Acceptance criteria:
- Console is a regular ASP.NET Core project with its own Marten/Postgres DB and RabbitMQ control queue.
- Accounts and Finance register the same control queue URI and unique service queue URIs using the original E0 `Wolverine.CritterWatch` 1.0.1 pin and event-store explorer where authorized; E13 later upgraded the current pin to 1.1.1.
- AppHost waits for console dependencies; missing `JASPERFX__LICENSEKEY` does not block free monitoring.

Tasks:
- [x] Create `src/CoreBanking.CritterWatchConsole` with `CritterWatch` + `WolverineFx.RabbitMQ`; follow official Fleet.RabbitMq sample.
- [x] Configure `builder.AddCritterWatch(...)` and `app.UseCritterWatch()` in console `Program.cs`; connect its own database and RabbitMQ.
- [x] Initially pin `Wolverine.CritterWatch` 1.0.1 for Accounts and Finance and call `AddCritterWatchMonitoring(consoleQueueUri, serviceQueueUri).EnableEventStoreExplorer = true`; set each service’s unique `ServiceName`. E13 upgrades the current pin to 1.1.1.
- [x] Add AppHost `AddProject` references, `WithReference()` to Rabbit/Postgres resources and `WaitFor()` dependencies; expose console endpoint. Configure dedicated console DB and the business/master DB references before startup.
- [x] Ensure license key is an optional secret/config value only for licensed actions; never put it in source or committed settings.

### E1 — Database-per-tenant and tenant resolution

**E1-S1 — Tenant registry and database selection.** *As a bank platform operator, I want each tenant mapped to its own database in each context so that bank data has an explicit isolation boundary.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Given tenant `harborcu`, when all context/bank databases are provisioned and registered, Marten resolves the mapping to `accounts-harborcu` (separate from `accounts-demobank` and both Finance DBs); no cross-context DB reuse.
- Given unknown/unprovisioned tenant, when a request/message arrives, it fails closed before database access and leaves no default-tenant writes.
- Unprovisioned DBs fail visibly before use. After DB creation, startup setup initializes Wolverine storage across registered tenant databases; repeatable setup is safe.

Tasks:
- [x] Define canonical tenant ids, `BankTenant` / `BankTenantRegistry`, `TenantDatabaseRegistry` and connection reference/config contracts in `CoreBanking.ServiceDefaults`; no shared domain model. `BankTenant.TenantId` is the stable canonical id (a string), not the realm name.
- [x] Implement an allowlisted per-service tenant-to-connection registry in each `Persistence/MartenConfiguration.cs`; after DB provisioning, register each mapping with `MultiTenantedDatabases(tenancy => tenancy.AddSingleTenantDatabase(connectionString, tenantId))`.
- [x] Configure `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = masterConnectionString)` and `AddResourceSetupOnStartup()` per service; use a master DB per context shared by that service's replicas and initialize Wolverine resources across mapped tenant DBs.
- [x] Define bank fixtures and provision each context/bank DB plus per-service master DB using `AddDatabase()` in `CoreBanking.AppHost/Program.cs`; use `WithReference()` and `WaitFor()` for service startup. Aspire resources do not create Marten tenant mappings.
- [x] Add idempotent database provisioning before tenant registration, then invoke Marten/Wolverine startup setup; add a `CoreBanking.TenantProvisioning` command or documented AppHost dev fixture.
- [x] Add tests for unknown tenant, wrong database mapping and repeatable schema setup.
- [x] Make tenant provisioning register the matching realm issuer and service-client configuration atomically with each tenant database mapping; reject partial provisioning.

**E1-S2 — Trusted tenant flow over HTTP and RabbitMQ.** *As a bank API client, I want tenant identity validated at ingress and propagated through messages so that requests cannot cross bank boundaries.* **Owner:** Backend · **Size:** M

Acceptance criteria:
- Given a validated Keycloak access token, the exact issuer maps through an allowlist to a bank tenant; route tenant, trusted `tenant` claim and registry entry must match before endpoint handlers acquire a tenant Marten session.
- Given an outgoing message, its explicit contract `TenantId` and Wolverine envelope tenant come from the validated tenant; consumers validate `IMessageContext.TenantId` before opening tenant data.
- Mismatched or missing tenant values are rejected/poisoned through configured Wolverine error handling without writing to another tenant.

Tasks:
- [x] Replace development-only bank-client auth with the E11 allowlisted issuer-to-tenant resolver in `CoreBanking.ServiceDefaults`; reject unknown issuer and route/claim tenant mismatch before Marten session creation. The resolver writes trusted internal `core_banking_tenant` from validated issuer after checking `tenant_id`; configure Wolverine HTTP with `opts.TenantId.IsClaimTypeNamed(BankTenantRegistry.CanonicalTenantClaim)`; validate its canonical value against issuer registry, route, envelope and Marten mapping before any session access. See the [Wolverine HTTP tenancy guide](https://wolverinefx.net/guide/http/tenancy).
- [x] Set the canonical verified tenant on outgoing messages and validate consumer `IMessageContext.TenantId` against contract and provisioned tenant registry; Finance native-mapper ingress validates tenant/body/headers before inbox DB selection. Invalid envelopes go to a master-inbox rejection handler and durable poison storage, never a default business DB.
- [x] Add `TenantId` to all integration contracts in their owning BC contracts assemblies and validate contract/envelope equality in consumers.
- [x] Test HTTP issuer/route/claim tenant mismatch and Rabbit envelope/contract tenant mismatch using validated identities and real broker-delivered Wolverine envelopes; assert durable poison and no cross-bank writes. Standalone tracked-session replay remains an E9 follow-up, not required in place of this stronger live-broker boundary check.
- [x] Cover realm-to-canonical-tenant authorization explicitly: tenant A realm/token on tenant B route, tenant claim inconsistent with registered issuer, unknown/retired realm mapping, wrong database registry entry; assert denial before any Marten session/write.

**E1 implementation evidence (2026-10-19):** Two provisioned banks (`demobank`, `harborcu`), exact-issuer named JWT schemes, canonical-tenant authorization, four isolated business DBs and per-context masters. Final broker/schema-inclusive cold suites passed **48/48 twice**, including two live schema reapplications per context with data/schema snapshots unchanged; see `docs/validation/e0-backend-slice.md` and Tester evidence.

### E11 — Identity, access policies, and actor audit

**E11-S1 — Bootstrap bank realms and resolve issuer to tenant.** *As a bank user, I want a seeded local identity in my bank's realm so that a fresh clone supports sign-in without manual identity setup.* **Owner:** Platform · **Size:** L

Acceptance criteria:
- AppHost starts Keycloak with imported development-only realm JSON for each synthetic bank and seeded demo clients/users/roles; no admin-console bootstrap is required.
- Only allowlisted exact issuer URLs map to provisioned `TenantId` values. Unknown issuer, invalid signature/audience/expiry, or route/claim tenant mismatch is rejected before Marten access.
- Aspire Keycloak builder and client API names/import behavior are source-verified; preview package compatibility, resolved image and browser-facing issuer/hostname alignment are checked against the selected release and live topology.

Tasks:
- [x] Pin preview Keycloak packages to `13.6.1-preview.1.26506.6` (recheck NuGet index/compatibility); use `builder.AddKeycloak("keycloak", port: 18080, adminUsername: ..., adminPassword: ...).WithoutHttpsCertificate().WithRealmImport("../../realms")` (no persistent volume) with secret Aspire parameters. See [AddKeycloak source](https://github.com/microsoft/aspire/blob/main/src/Aspire.Hosting.Keycloak/KeycloakResourceBuilderExtensions.cs).
- [x] Record resolved image `quay.io/keycloak/keycloak:26.6.4` (package default tag was `26.6`) and verify manifest for this package; HTTPS is conditional on TLS configuration.
- [x] Add `Aspire.Keycloak.Authentication` to services and use separate named-realm registrations, e.g. `AddKeycloakJwtBearer("keycloak", "demobank", "demobank")`; see [client extension source](https://github.com/microsoft/aspire/blob/main/src/Components/Aspire.Keycloak.Authentication/AspireKeycloakExtensions.cs). Package/Aspire compatibility and actual issuer URL behavior verified locally; see `docs/validation/e0-platform-smoke.md`.
- [x] Add top-level complete Keycloak realm-export JSON files under `realms/`, with local-only clients, all five human roles, stable customer ownership claims, service clients, signed negative-token clients, and a public S256-PKCE browser client plus deterministic users; exclude production secrets. `WithRealmImport` consumes top-level `.json` files only; subdirectories are ignored and an already-existing realm is skipped (see [Keycloak import/export documentation](https://www.keycloak.org/server/importExport)).
- [x] Document initial-import-only behavior and add a safe disposable Keycloak volume reset or deliberate import/update workflow; persistent data volumes do not reconcile changed JSON.
- [x] Implement exact-issuer resolution in `BankTenantRegistry` in `CoreBanking.ServiceDefaults` mapping exact validated issuer URLs to stable canonical `TenantId` and tenant DB registry; realm names are not assumed to equal business tenant IDs. Accept only configured realms/JWKS and validate issuer, audience, signature and lifetime.
- [x] Register a named `JwtBearer` scheme per allowlisted realm with separate Authority, expected issuer and audience; optionally use a policy scheme to route on parsed-but-unvalidated `iss` only among those fixed names. The chosen scheme must validate signature, expiry, exact issuer and audience. See [JWT bearer](https://learn.microsoft.com/aspnet/core/security/authentication/configure-jwt-bearer-authentication) and [policy schemes](https://learn.microsoft.com/aspnet/core/security/authentication/policyschemes).
- [x] Configure each realm using a unique named scheme through `AddKeycloakJwtBearer(serviceName, realm, schemeName)`; do not repeatedly register the default `Bearer` scheme. Authority, discovery issuer and token `iss` verified live against the browser-reachable localhost URL. Browser/OIDC callback testing remains a separate open task below.
- [x] Add startup/health validation that each mapped realm tenant has provisioned context databases; fail closed on missing or conflicting mappings.
- [x] Add issuer allowlist, unknown issuer, wrong audience, expired token and mismatched route/claim tenant tests for every realm, including realm A token against realm B URL/tenant.
- [x] Exercise an actual browser login and API validation per realm; assert Keycloak discovery issuer, token `iss`, configured Authority, callback/redirect URLs and browser-reachable hostname match exactly. Test internal-container versus browser-facing address differences. Verified real form login + authorization-code/S256 PKCE + callback exchange + Accounts `/ping` 200 for both banks; internal Keycloak Host discovery preserves public issuer. See `docs/validation/e11-identity.md` and the repeatable `src/CoreBanking.AppHost/scripts/browser-login.py` helper. Containerized APIs are not claimed.


**E11-S2 — Enforce banking roles and audit actors.** *As a bank supervisor, I want role-specific permissions and attributed account events so that access and changes are reviewable.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Policies distinguish `customer`, `teller`, `customer-service`, `ops` and `auditor`; no role grants cross-tenant access or platform administration by default.
- Sensitive Wolverine.Http endpoints require the declared role/policy and account/party ownership scope; handlers enforce equivalent authorization for messages and scheduled commands.
- Relevant Marten events carry actor kind/subject, validated issuer/realm, tenant, correlation and causation; no token or credential is stored in event payload/metadata.

Tasks:
- [x] Define role-to-policy mapping and tenant/account ownership checks in `CoreBanking.ServiceDefaults` or API-specific authorization modules; document least privilege and the optional isolated `platform-admin` realm.
- [x] Register one named JWT bearer scheme per allowed realm with expected audience and issuer; use a policy scheme only to dispatch among fixed schemes based on parsed `iss`, never to permit arbitrary discovery. Test realm-to-tenant authorization and ensure realm string is not treated directly as canonical `TenantId`.
- [x] Configure Wolverine HTTP authorization with `app.MapWolverineEndpoints(opts => opts.RequireAuthorizeOnAll())` plus `[AllowAnonymous]` exceptions, or per-endpoint `RequireAuthorization()` conventions and `[Authorize]`; explicitly bind the intended named JWT scheme/policy. See [Wolverine HTTP authorization](https://wolverinefx.net/guide/http/authorization).
- [x] Add handler-level authorization for sensitive commands, including Rabbit consumers; do not rely on HTTP middleware alone.
- [x] Add a request/message audit context abstraction carrying subject/client id, issuer, canonical tenant, correlation and causation without coupling domain events to ASP.NET types; keep roles/scopes inside the authorization boundary rather than propagating them as message headers.
- [x] Treat username/selected identity headers as audit context only, not standalone authorization; Rabbit publisher credentials/permissions establish service provenance. Do not forward whole JWTs/claims or assume a signed actor assertion/token-exchange exists. Stronger delegated-user proof is not implemented or claimed unless scope later requires it.
- [x] Explicitly enable `opts.Events.MetadataConfig.UserNameEnabled`, `CorrelationIdEnabled`, `CausationIdEnabled`, and `HeadersEnabled`; these are opt-in. Before append/save set session `LastModifiedBy`, `CorrelationId`, `CausationId`, and `SetHeader(...)` for the stable Keycloak subject and canonical tenant. See [Marten event metadata](https://martendb.io/events/metadata.html). Keep `UserName`/`LastModifiedBy` as display actor only; never store tokens or unnecessary PII.
- [x] Add access-matrix tests for customer ownership, teller operations, customer-service read limits, ops EOD, auditor read-only and cross-bank denial.
- [x] Test same bank tenant under a mismatched realm, same realm with wrong tenant claim/route, unknown issuer, browser-visible issuer mismatch, wrong audience and token from bank A presented to bank B; assert denial before Marten access.

**E11-S3 — Authorize service-originated messages and jobs.** *As a service owner, I want consumers to authenticate the publishing service and constrain its permissions so that broker messages cannot cross bank or operation boundaries.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Envelope metadata carries only username and explicitly allowlisted audit attributes needed downstream; those headers are context, not proof of human authority. Consumers validate canonical tenant and authorize using trusted service/client permissions; no bearer tokens/full claims are forwarded.
- If stronger delegated-user authorization across services is required, a separate verified signed-proof/token-exchange mechanism is designed; basic Wolverine username/header relay alone is not human authentication and never grants roles. Until decided, sensitive message handlers authorize the authenticated service client and validate tenant scope.
- Scheduled/EOD messages use narrow service client-credentials identities; initiating human provenance, if any, is audit-only and distinct from the authenticated service actor.

Tasks:
- [x] Use verified `EnableRelayOfUserName`, `PropagateIncomingHeaderToOutgoing(...)`/`PropagateIncomingHeadersToOutgoing(...)` or `IEnvelopeRule` for minimal audit metadata; attach allowlisted values at authenticated ingress. Source: [Wolverine LLM guide](https://wolverinefx.net/llms-full.txt).
- [x] Document RabbitMQ trust: broker and authenticated publisher service accounts are trusted transport principals; actor username/subject/issuer/tenant headers are audit context only. Authorize each message handler as the service client; validate any tenant-specific permission before a store operation. Stronger delegated-user authorization/token exchange is accepted out of scope.
- [x] Add per-service/per-tenant Keycloak service clients and client-credentials acquisition for EOD/month-end/scheduled messages; constrain scopes/permissions and secret storage.
- [x] Validate service principal, canonical tenant/envelope/contract match and operation permission in consuming handlers; separate authenticated service actor from initiating-user audit provenance. Do not treat relay headers as verified roles.
- [x] Add Rabbit integration tests for forged/overridden audit headers, actor/tenant mismatch, untrusted publisher, unauthorized service client and valid service identity; assert no state/outbox writes on rejection. No end-user delegation proof test is claimed because no delegation design is selected or required.

### E2 — Party & synthetic onboarding

**E2-S1 — Register and screen a synthetic party.** *As a bank onboarding clerk, I want to register a party and receive a deterministic simulated KYC decision so that account opening has an auditable eligibility fact.* **Owner:** Backend · **Size:** M

Acceptance criteria:
- Given a valid synthetic party, `POST /tenants/{tenantId}/parties` creates a Party stream and an onboarding case.
- When the fixture rule approves/rejects, the stream records decision and reason code; no real identity evidence/vendor call is used.
- Only `PartyEligible` can authorize an account opening; rejection leaves no account.

Tasks:
- [x] Create `src/CoreBanking.Party.Service` with Wolverine.Http, Wolverine, Marten and service-specific tenant database config.
- [x] Add `Party`, `OnboardingCase` aggregates and event types under `Domain/`; add `RegisterParty` and `RunSyntheticKyc` handlers with aggregate workflow where appropriate.
- [x] Add `POST /tenants/{tenantId}/parties` and status GET endpoint; map via `MapWolverineEndpoints()`.
- [x] Publish versioned `PartyEligible` / `PartyIneligible` from local transaction outbox; exclude PII/evidence details.
- [x] Add fake KYC rules and deterministic fixtures under `CoreBanking.DemoFixtures`; mark non-production clearly.

**E2-S2 — Tenant-safe onboarding status.** *As a bank operator, I want to retrieve the party's onboarding history so that I can explain account eligibility decisions.* **Owner:** Tester · **Size:** S

Acceptance criteria:
- Given an authorized tenant and party id, status shows current projection and last update position.
- Given the same party id under another tenant, no information is exposed.

Tasks:
- [x] Add `OnboardingStatus` projection/read model in `Party.Service/Persistence/Projections.cs`, register `ProjectionLifecycle.Async`, and configure `AddAsyncDaemon()` in Party.
- [x] Add tenant isolation and projection freshness tests in `CoreBanking.Tests/PartyOnboardingTests.cs` (reuse the existing shared Aspire runtime fixture).
- [x] Add real HTTP tests for status/authorization behavior after endpoint API version is pinned (existing Aspire fixture rather than a separate Alba harness).

**Validation:** Wolverine 6.51.1 / Marten 9.50.3 APIs compiled; build 0 warnings/errors; contracts 53/53. Two consecutive cold full Aspire suites each passed 127/127, failed/skipped 0. Podman `ps -a` and service/DCP process checks empty afterward. Tests retain strict no-write/ownership/tenant/provenance assertions. See `docs/validation/e2-party.md`.

**E2-S3 — Party-owned synthetic profiles.** *As a bank onboarding clerk, I want
to manage fictional person/organization profiles without spreading identity
details into other bounded contexts.*

- [x] Optional structured registration profile; existing minimal registration and
  deterministic screening unchanged.
- [x] Party-only mutable Marten document with legal/preferred/trading names,
  typed addresses/contacts and strictly prefixed synthetic country/type tax IDs.
- [x] Tenant-authorized profile GET/full-replacement PUT; customer self-read,
  staff-only mutation, masked-only tax output and no-write validation failures.
- [x] No structured profile data in events, integration messages or diagnostic
  responses; Keycloak remains the authentication authority.
- [x] Extend the existing serialized Aspire tests for profile lifecycle,
  privacy/eligibility invariants, idempotency, and role/tenant/ownership denials.

The model deliberately excludes real KYC, beneficial ownership, profile
history, encryption and concurrency tokens. See
`docs/validation/e2-party.md` and the README for limits and validation commands.

### E3 — Product Catalog and immutable versions

**E3-S1 — Publish effective-dated deposit products.** *As a product manager, I want to create and publish versioned savings terms so that each account can retain the terms in force when it opened.* **Owner:** Backend · **Size:** M

Acceptance criteria:
- A product version includes effective date, currency, rate, fee rules, day-count convention and rounding policy.
- Published version is immutable; changes create a new version with explicit effective date.
- Account opening references an eligible version and stores a terms snapshot.

Tasks:
- [x] Create `src/CoreBanking.Products.Service` and tenant-scoped Marten configuration.
- [x] Implement `DepositProduct` aggregate events (`ProductDrafted`, `ProductTermsDefined`, `ProductVersionPublished`, `ProductRetired`) and version document.
- [x] Add product command handlers and validation for effective-date ordering and supported currency/rate values.
- [x] Publish `ProductVersionPublished` DTO from `CoreBanking.Products.Contracts` after local commit.
- [x] Add tests proving published version immutability and new-account-only effect of later versions.

**E3-S2 — Product read API and catalog projection.** *As bank staff, I want to query available product versions so that I can select the correct terms when opening an account.* **Owner:** Backend · **Size:** S

Acceptance criteria:
- Query returns only published/effective products for the requested tenant/date.
- Retired and future-dated products are not offered as currently available.

Tasks:
- [x] Add query/read model and HTTP GET endpoint in `Products.Service/Features/` (established vertical-slice convention, superseding the original `Endpoints/` path) using `MapWolverineEndpoints()`.
- [x] Add temporal/effective-date boundary tests, including timezone/business-date behavior.

**Validation:** [E3 API and evidence](../validation/e3-products.md). Build: 0 warnings/errors; contracts: 56/56; two consecutive cold full Aspire suites: 155/155 each, no failures/skips, runtime empty afterwards.

### E4 — Deposit Accounts lifecycle and sub-ledger

**E4-S1 — Open eligible deposit account.** *As a bank clerk, I want to open an account for an eligible party on an immutable product version so that the account has an auditable start state.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Account opening requires same-tenant `PartyEligible` and published product version.
- `AccountOpened` includes immutable product terms snapshot and opening date; duplicate idempotency key returns the existing account.
- Finance receives one account-opened fact and books one balanced opening journal as configured.

Tasks:
- [x] Implement the `DepositAccount` event-sourced aggregate and lifecycle events in Accounts.
- [x] Add the account-opening vertical slice with tenant-scoped Marten session and verified event-stream append.
- [x] Require same-tenant `PartyEligible` and the available product version effective on the requested business date.
- [x] Add HTTP open/status endpoints and use `MapWolverineEndpoints()`.
- [x] Publish `AccountOpened` via durable outbox; Finance consumer writes one balanced, idempotent opening journal.

**E4-S2 — Post deposit/withdrawal and hold operations.** *As an account servicing operator, I want to post permitted account transactions and holds so that sub-ledger state reflects the account's lifecycle and available funds.* **Owner:** Backend · **Size:** XL

Acceptance criteria:
- Deposits, withdrawals, holds and releases append immutable events; idempotency prevents double posting.
- Frozen/dormant/closed state blocks prohibited debits; holds cannot exceed available balance.
- All monetary values use a documented minor-unit/decimal strategy and a single account currency.

Tasks:
- [x] Implement deposit, withdrawal, hold-placement and hold-release vertical slices with event-sourced decisions.
- [x] Add tenant-scoped idempotency records keyed by caller key and operation purpose.
- [x] Publish `AccountTransactionPosted` with stable source event id, currency, business date and operation key.
- [x] Register account transaction/balance read models with `ProjectionLifecycle.Async`, configure `AddAsyncDaemon()` in Accounts, and expose current/available balance with projection position.
- [x] Add lifecycle tests for frozen, dormant, closed and held funds.

**E4-S3 — Temporal balance and lifecycle controls.** *As an auditor, I want to query account state as of a business date and see freeze/dormancy/closure events so that historical decisions are explainable.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- `GET .../balance?asOfTimestamp=` returns timestamp-based replay and its persisted event timestamp boundary/watermark; separate `businessDate` queries require a documented effective-time policy.
- A freeze does not erase or rewrite prior postings; as-of balances before/after events are reproducible.
- Timestamp replay is not described as business-effective-date replay. Invalid timestamps are rejected; timezone, late-arrival and correction rules for business dates are explicit and tested.

Tasks:
- [x] Implement recorded-time replay for account balance queries by filtering persisted Marten stream events through the requested event-timestamp boundary; return the last included event timestamp and global sequence watermark.
- [x] Keep event metadata `Timestamp` distinct from domain `OccurredAt` / business-effective date. Define separate query semantics and replay policy for late/corrected facts in the [money-semantics documentation](../architecture/money-semantics.md).
- [x] Establish baseline replay correctness; indexed/snapshot optimization remains deferred until profiling demonstrates a need.
- [x] Add freeze/unfreeze/dormancy/close event handlers and HTTP routes.
- [x] Add cutoff tests distinguishing persisted event `Timestamp` from `OccurredAt` / business date, including backdated postings and replay boundaries; correction and non-UTC-offset cases are covered by the E4 validation suite.

**Validation:** [E4 Accounts lifecycle and sub-ledger evidence](../validation/e4-accounts.md). Build: 0 warnings/errors; two consecutive passing full Aspire suites: 165/165 each; contracts: 56/56.

### E5 — Interest & Fees, EOD and month-end

**E5-S1 — Calculate deterministic daily accrual batch.** *As an operations user, I want to calculate daily interest and fees for a bank business date so that balances reflect published product terms without duplicate accruals.* **Owner:** Backend · **Size:** XL

Acceptance criteria:
- Batch is keyed by tenant, explicitly defined bank business date, run type and calculation/product version; replay is idempotent. Define timezone, cutoff, holiday calendar, day-count and late-posting treatment.
- Calculation records rate version, basis balance, day-count, rounding and amount for audit.
- Each result posts through Accounts and results in corresponding Finance facts; no multi-service transaction is claimed.

Tasks:
- [x] Create `src/CoreBanking.Accruals.Service` and `AccrualBatch`/calculation aggregate events.
- [x] Define explicit demo day-count and rounding policy; use synthetic account data.
- [x] Implement `RunDailyAccrual` batching by tenant/account and persist checkpoint/results before publishing account accrual commands.
- [x] Add unique accrual operation keys and resume logic for partial batch failure.
- [x] Record business-effective date and source event timestamp/stream version for accrual inputs and results.
- [x] Define closed-period late-fact treatment and use an injectable `TimeProvider` for repeatable schedule/timestamp behavior; see [E5 late corrections and deterministic time](../validation/e5-late-corrections.md).
- [x] Add golden tests covering leap day, rounding, product-version selection, partial posting retry, and duplicate daily run.

**E5-S2 — Schedule runs and capitalize period interest.** *As a bank operations scheduler, I want to trigger EOD and month-end jobs at business-calendar cutoffs so that daily accrual and capitalization happen in the correct period.* **Owner:** Platform · **Size:** L

Acceptance criteria:
- Daily and month-end messages survive process restart using configured durable scheduling/storage.
- Repeated schedule delivery is idempotent; stale/duplicate hold-expiry messages cannot alter confirmed holds.
- Business date and timezone are explicit in messages and audit facts.

Tasks:
- [x] Configure durable recurring daily and month-end schedules using Wolverine's scheduler, with explicit `America/New_York` dates and stable run keys.
- [x] Implement daily accrual and month-end capitalization flows through Accounts with checkpoint/acknowledgement handling.
- [x] Publish daily and capitalization completion facts for Finance period-close gates.
- [x] Add restart and DST/business-calendar schedule tests; the restart test exercises Wolverine's PostgreSQL durable scheduler in a second host, and no hold-expiry workflow is currently implemented. See [E5 schedule and late-correction validation](../validation/e5-late-corrections.md).
- [x] Document the demo calendar: every calendar day, 17:00 daily and 17:05 on dates 28–31, with capitalization only on the month's final day. No holiday adjustment or fast-forward clock is provided.

### E6 — General Ledger, Statements, trial balance and as-of reporting

**E6-S1 — Post balanced GL transactions from sub-ledger facts.** *As a controller, I want each source account event mapped to a balanced general-ledger journal so that bank totals reconcile to the sub-ledger.* **Owner:** Backend · **Size:** XL

Acceptance criteria:
- Each journal balances debit/credit per tenant and currency; source-event id uniqueness prevents repeat posting.
- One source fact produces no more than one GL transaction; failed/unbalanced postings are not committed.
- Trial balance is derived from Finance-owned events/projections only.

Tasks:
- [x] Create Finance journal posting and map account transaction and accrual facts to balanced GL entries.
- [x] Implement source-event idempotency and double-entry validation before appending GL events.
- [x] Add Wolverine handlers to consume integration facts via durable inbox and Marten transaction.
- [x] Register the Finance-owned trial-balance projection with `ProjectionLifecycle.Async`, run it through Finance's async daemon, and expose tenant/currency freshness.
- [x] Add integration tests for balanced deposits/withdrawals, duplicate delivery, holds/releases without GL postings, and tenant/currency-isolated trial-balance freshness.
- [x] Add explicit imbalance-rejection and projection rebuild/recovery tests; test-host runtime verification passed. See [E6 Finance posting and projection recovery evidence](../validation/e6-finance-recovery.md).

**E6-S2 — Close periods and produce statements.** *As a bank controller, I want period-close and statement artifacts so that end-of-period reports are reproducible from account facts.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Period cannot close until required accrual, capitalization and GL validation results are present.
- Statement output is tenant/account/date scoped, records a projection/event watermark and is immutable once issued (correction creates a replacement).
- Query exposes projection freshness; no reads from Accounts' database.

Tasks:
- [x] Implement the `AccountingPeriod` stream and close gates for daily receipts, month-end capitalization, and a current balanced trial balance.
- [x] Register the Finance-owned statement projection with `ProjectionLifecycle.Async`/Finance's async daemon and publish `StatementAvailable` after issuance/reissue.
- [x] Add Finance HTTP endpoints for close, period read, trial balance, issue/reissue, and statement read with tenant-scoped freshness/watermarks.
- [x] Add captured-snapshot statement tests comparing exact lines with known Finance journal facts and asserting independent trial-balance/statement projection lag and recovery in both tenant DBs. Original revisions remain immutable; reason-coded reissue includes later-recorded, in-period facts. Combined targeted Finance runtime tests passed **8/8**; see [E6 validation evidence and test-seam limits](../validation/e6-finance-recovery.md). This is not a parameterized recorded-time statement replay API.
- [x] Add correction/re-issue flow that appends a replacement statement event, never mutates issued history.

### E7 — Cross-cutting contracts, durability, error policy, idempotency

**E7-S1 — Versioned inter-context contracts.** *As a service owner, I want stable versioned DTOs so that contexts can evolve without sharing their internal models.* **Owner:** Architect · **Size:** M

Acceptance criteria:
- Per-BC contracts projects contain only their owned integration messages; the shared `CoreBanking.Contracts.Abstractions` kernel contains no messages. Publisher owns events; consumer/handler owns commands. This supersedes the original shared-contracts project convention.
- Commands are directed requests; past-tense events describe committed facts.
- Contract compatibility tests validate additive evolution and tenant/correlation metadata.

Tasks:
- [x] Define all proposal 05 messages in `src/CoreBanking.{Party,Products,Accounts,Accruals,Finance}.Contracts`; migrate the original shared project to per-BC ownership and the message-free `CoreBanking.Contracts.Abstractions` kernel. Preserve existing wire identities with verified Wolverine `[MessageIdentity]` aliases, including `AccountOpened` and Finance EOD jobs.
- [x] Add contract version policy, required tenant/account/product/business-date fields and serialization tests.
- [x] Cover all five assemblies in `CoreBanking.Contracts.Tests`: JSON round-trip/additive evolution, tenant/correlation metadata, pinned wire aliases, ownership/namespace alignment, message-free kernel and no Marten/service/other-BC contract references.
- [x] Document queue ownership, producer/consumer matrix and topology in `docs/architecture/messaging.md`.

**E7-S2 — Durable transactions, error queues, retries and idempotency.** *As an operator, I want messages to survive outages and failed work to be inspectable/replayable so that bank facts are neither silently lost nor duplicated.* **Owner:** Backend · **Size:** L

Acceptance criteria:
- Services run in `DurabilityMode.Balanced`, `AutoApplyTransactions()`, `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = ...)`, and `AddResourceSetupOnStartup()`; local state and messages commit together and storage is initialized across tenant DBs.
- Transient failures follow a bounded Wolverine retry policy; exhausted messages enter Wolverine error queues and can be replayed after repair.
- This sample deliberately disables native Rabbit DLX and uses Wolverine error queues, following Fleet.RabbitMq; verify against pinned transport/endpoint durability. Dedupe guards protect replay. This is a project policy, not a universal DLX limitation.

Tasks:
- [x] Add common host setup to each service `Program.cs`: `Durability.Mode = DurabilityMode.Balanced`, `AutoApplyTransactions()`, `.IntegrateWithWolverine(x => x.MainDatabaseConnectionString = ...)`, and `AddResourceSetupOnStartup()`.
- [x] Configure producer/consumer topology and durable inbox/outbox. E7 and E13 verify the selected queue ownership, retry/error policy, and native-DLX disablement for the configured durable endpoints.
- [x] Follow Fleet.RabbitMq's deliberate policy: disable native Rabbit DLX and configure Wolverine retry/error queues; validate every endpoint durability mode. This is this application's choice, not a claim that native DLX is universally unsupported.
- [x] Implement idempotency keys for HTTP commands and stable source-event keys for downstream consumers.
- [x] Add Wolverine integration tests for outbox publish, duplicate delivery, transient retry and error-queue replay (real Rabbit broker plus exact-envelope durable inbox/error-store inspection; validated twice on cold Podman Aspire startup).
- [x] Enable verified `opts.EnableRelayOfUserName = true` where HTTP-to-message username audit relay is needed; it relays `HttpContext.User.Identity.Name` into `IMessageContext.UserName` / `Envelope.UserName` (not the full principal). See [Wolverine LLM guide](https://wolverinefx.net/llms-full.txt), “Tracking User Name”.
- [x] At authenticated HTTP ingress attach a minimal allowlist of audit headers, then propagate using `opts.Policies.PropagateIncomingHeaderToOutgoing(...)` / `PropagateIncomingHeadersToOutgoing(...)` or a verified `IEnvelopeRule`/metadata rule; see [Wolverine LLM guide](https://wolverinefx.net/llms-full.txt), “Propagating Headers”. Do not propagate bearer tokens, all claims or roles as trusted authority; consumers validate tenant and authorize against publisher/service permissions.
- [x] Test verified username/header propagation as audit context and separately authorize message handlers as the trusted service/client; do not use relay headers as human proof. Existing strict Finance publisher/tenant validation tests remain unchanged; E7 username/header propagation and token/role leakage tests passed in both cold suites. Stronger user-delegation/token-exchange design is not part of this accepted scope.
- [x] Ensure correlation/causation and actor provenance propagate without putting bearer tokens into logs, persisted envelopes beyond required lifetime, or domain-event payloads.

### E8 — Observability and CritterWatch walkthrough

**E8-S1 — Monitor service and event-store operations.** *As an operator, I want to inspect each service queue, event store and projection progress so that I can diagnose a stalled EOD run.* **Owner:** Platform · **Size:** M

Acceptance criteria:
- Console is a separate project and separate Postgres database, connected to shared Rabbit control queue; each service has its unique queue URI and `ServiceName`.
- Event store explorer is enabled only for intended services and test data is synthetic.
- Read-only monitoring works without a commercial key; optional key propagation is tested, while licensed operator actions remain unverified.

Tasks:
- [x] Verify direct and resolved package references against the pinned Fleet.RabbitMq sample; align CritterWatch's transitive Wolverine packages with this solution's pinned Wolverine line.
- [x] Verify all five `AddCritterWatchMonitoring(consoleQueueUri, serviceQueueUri)` registrations, distinct service/control identities, shared telemetry queue, native-DLX policy, and intended synthetic-only event explorer opt-in.
- [x] Configure console `builder.AddCritterWatch(...)` and `app.UseCritterWatch()` with its dedicated Marten DB/control queue; initialize and verify the console's event-store schema.
- [x] Verify `AddPostgres()`, `AddDatabase()`, `AddRabbitMQ()`, `WithReference()` and `WaitFor()` in `CoreBanking.AppHost`, including explicit tenant/master connection mappings.
- [x] Validate optional `JASPERFX__LICENSEKEY` propagation from normalized `JasperFx:LicenseKey` config without committing, logging, or storing a real key.
- [x] Add a targeted keyless Aspire regression test for persisted service telemetry, control-queue identities, the live shared-queue consumer, no native DLX, and the dedicated console event store.

Runtime observations and package comparison: [E8 CritterWatch validation](../validation/e8-critterwatch.md). This verifies read-only monitoring, not licensed operator actions or service-side event payload access.

**E8-S2 — Demonstrate operations/failure recovery.** *As a demo presenter, I want a repeatable outage and replay scenario so that the monitoring story is observable.* **Owner:** Docs · **Size:** S

Acceptance criteria:
- Demo clearly distinguishes service health, Rabbit listener health, backlog/error queues and event-store/projection state.
- [x] Recovery after bounded retry and stable-run-key replay is visible and does not duplicate account/GL effects.
- [x] Recovery after an in-flight Finance service restart is visible and does not duplicate account/GL effects; the Finance inbox envelope remained pending across the process restart and completed against the unchanged stores.

Tasks:
- [x] Add Development-only fault switches to Accruals/Finance with explicit safe defaults; both require `DemoFaults:Enabled=true`, an actual Development environment, and an authorized `ops` request to arm a tenant/date-scoped one-shot fault.
- [x] Add demo assertions for EOD accepted-to-recorded progress, induced failure, bounded durable retry, account/GL single effects and Finance projection completion; existing stable-run-key replay test asserts no duplicate Account/Finance effects.
- [x] Capture stable service/queue identifiers and expected CritterWatch service, Rabbit consumer, durable backlog/error, event-store and projection views in [E8 validation](../validation/e8-critterwatch.md).
- [x] Verify in-flight service restart recovery in an isolated runtime: preserve a pending durable request, restart only the fixture-owned service against the same message/event stores, and assert eventual completion plus unchanged single Account/GL effects. See the [Finance restart regression evidence](../validation/e8-critterwatch.md#in-flight-restart-verification-2026-10-31).

**Status: complete for the scoped E8-S2 acceptance criteria.** The 2026-10-31 restart regression closes the remaining restart item; paid CritterWatch actions remain unverified and out of scope. See [E8 validation](../validation/e8-critterwatch.md#e8-s2-operations-and-failure-recovery).

2026-10-28 restart probe: the fixture-owned Finance inbox and in-flight database
wait were observed, but Aspire's resource-specific stop command returned
failure. That experiment did not verify recovery; it is superseded by the
passing [2026-10-31 restart verification](../validation/e8-critterwatch.md#in-flight-restart-verification-2026-10-31).

### E9 — Testing strategy and CI

**E9-S1 — Domain and HTTP tests.** *As a maintainer, I want fast tests for domain invariants and endpoints so that regressions are caught before infrastructure tests.* **Owner:** Tester · **Size:** L

**Status:** Complete for the explicitly accepted example scope. On 2026-11-01,
Brad accepted “current fast guards plus real-persistence integration coverage
as the example’s E9-S1 scope, documenting limitations.” This supersedes the
earlier partial-scope disposition, not the limitations of individual fixtures.

Acceptance criteria (accepted example scope):
- Account/product/party/accrual/GL core rules have the documented fast invariant/precondition guards plus real-persistence command integration coverage; exhaustive offline unit coverage of every command is not required or claimed.
- HTTP behavior is covered through Alba with tenant authorization and expected responses.
- No test requires real KYC, bank, payment or CritterWatch commercial service.

Tasks:
- [x] Keep context/domain tests in the existing `CoreBanking.Tests` project and shared contract tests in `CoreBanking.Contracts.Tests`; organize by test class and CI selector instead of creating per-context projects.
- [x] Add fast tests for exposed Product and Accruals pure surfaces: product terms validation and event application, account snapshot business-date reads, and daily/capitalization batch state and replay-deduplication reducers. Extract daily interest/fee rounding to a behavior-preserving internal pure calculator used by the production handler and tested without persistence. Product publication state/version preconditions now also have a fast pure guard test; persistence and product-term definition guards remain covered by integration tests. This combination meets the accepted example scope, without claiming exhaustive per-command unit coverage.
- [x] Add Alba tests for Accounts Wolverine.Http registration, status/error responses, authorization and tenant path handling; pinned Alba/Wolverine.Http setup is runtime verified. This bounded Accounts coverage does not claim every context's HTTP surface.
  - [x] Pin Alba 8.5.3 and exercise real production Accounts read-route discovery and `AccountRead` metadata in an infrastructure-free host: anonymous `401` challenges on both routes, unknown-route `404`, all five allowed roles reaching the real endpoint/read path for an unknown account (`404`), unrelated-role `403`, and tenant-route mismatch `403` before querying. Synthetic test claims bypass JWT validation; no successful persisted account response or full production startup is claimed. [Targeted validation](../validation/e9-domain-tests.md#authenticated-follow-up--2026-10-31).
  - [x] Execute production Accounts `Program` through Alba with real PostgreSQL/Marten in fixture-owned schemas and the disposable Keycloak realms. Verify successful persisted scoped/unscoped reads for both banks and all five roles, response fields/canonical tenants, real missing-account `404`, anonymous/tampered-signature `401`, forbidden service identities and tenant paths, customer ownership and cross-database isolation. Both write routes also exercise authentication/role denials and invalid-request `400` without events. External Wolverine transports are disabled only on this host; no Rabbit delivery or successful account-opening flow is claimed. The other production HTTP contexts are covered by the following independent bullets. [Production-host validation](../validation/e9-domain-tests.md#production-accounts-alba-and-persistence--2026-10-31).
- [x] Expand production Alba HTTP coverage to Party and Products for both banks using the shared Aspire infrastructure, real Keycloak JWT validation and per-run schemas. Cover defined scoped routes, persisted registration/profile/KYC and draft/terms/publication/catalog/retirement workflows; customer-owned Party profile access, allowed read-policy boundaries, anonymous/tampered-token and role/tenant denials, missing resources and representative invalid/conflicting commands. Read-only/denied/error calls preserve stable business/event/outbox rows in both contexts' master and bank schemas. External transports are disabled only in these hosts; no duplicate consumers or broker-delivery claim. Final combined selector **108/108**, **0 failed/0 skipped**, **1m38s** adapter duration (113s wall); final Release build **0 errors/17 NU1507 warnings**, **0.85s**. No post-change full-suite run. [Route matrix, commands and limits](../validation/e9-domain-tests.md#production-party-and-products-alba-http--2026-11-01).
- [x] Add production Finance and Accruals Alba coverage for both banks using real Keycloak JWT validation, isolated Marten/Wolverine schemas, persisted Finance projection/period/statement responses, representative role/tenant/input denials, and queued close/statement/daily/month-end commands with audit metadata. Development-only month-end mapping is verified. `202 Accepted` is not treated as a completed close, statement or accrual run; external transports are disabled and no broker-delivery claim is made. Combined Accounts/Party/Products/Finance/Accruals production HTTP selector **44/44**, **0 failed/0 skipped**, **17s** test-adapter duration; Release build **0 errors/16 NU1507 warnings**. No full-suite rerun at that stage; the subsequent accumulated run passed **367/367**. [Routes, assertions, cleanup and evidence](../validation/e9-domain-tests.md#production-finance-and-accruals-alba-http--2026-11-01). E9-S1 is complete for the subsequently accepted fast-guard plus real-persistence integration scope.
- [x] Exercise JWT validation and endpoint authorization for both banks using valid tokens and invalid expired, wrong-audience, unknown-issuer and mismatched-tenant tokens, plus cross-bank requests; never use production signing keys. `IdentityTokenTests` uses Keycloak-issued tokens for wrong-audience/expiry and tenant-claim cases, an ephemeral locally generated RSA key for the untrusted issuer, and valid teller tokens for cross-bank denials; `AccessPolicyTests` covers all five roles in both realms. These are Aspire integration tests, not deterministic offline JWT fixtures. See [E11 identity validation](../validation/e11-identity.md#final-e11-validation-2026-10-20) for the recorded live run.
- [x] In integration tests, exercise browser-facing login and token validation for both realms; assert authority/discovery issuer, token `iss`, callback URL and browser/container host alignment. `BrowserFacingLoginTests` performs a headless, form-driven authorization-code + S256 PKCE flow against real Keycloak for both realms, checks state/nonce/callback and issuer/audience claims, then sends the access token to production Accounts `/ping`. It verifies browser-facing `localhost` metadata and callback alignment; it does not launch a visual browser or containerize the API. See [E9 login regression](../validation/e9-domain-tests.md#authorization-code-login-regression--2026-10-31).
- [x] Cover product immutability, party gating, lifecycle, rounding, journal balance, timestamp replay vs business-effective time, and async projection lag/rebuild for tenant DBs. Existing successful test evidence is mapped in [E9 domain-test audit](../validation/e9-domain-tests.md#existing-domain-coverage-audit).
  - [x] Product versions and account snapshots stay immutable; party eligibility gates opening; lifecycle transitions enforce state and close rules. [E2](../validation/e2-party.md#final-acceptance-evidence-2026-10-20) · [E3](../validation/e3-products.md#validation-evidence) · [E4](../validation/e4-accounts.md#evidence).
  - [x] Accrual rounding and journal balance are exercised, including rejection without persisted side effects. [E5](../validation/e5-late-corrections.md#evidence) · [E6](../validation/e6-finance-recovery.md#targeted-validation) · [E9 focused validation](../validation/e9-domain-tests.md#validation--2026-10-28).
  - [x] Account recorded-time replay distinguishes persisted event time from backdated business date; Finance projection lag/recovery and rebuild are exercised against both tenant databases. [E4](../validation/e4-accounts.md#evidence) · [E6](../validation/e6-finance-recovery.md#e6-s2-captured-statement-snapshots-and-independent-lag).
  - [x] Add fast Finance aggregate tests for supported currencies, multi-line journal balance, sub-cent rejection, invalid line/identity/timestamp guards, rejection without state mutation, and legacy source-identity replay compatibility. [Targeted validation](../validation/e9-domain-tests.md).
  - [x] Add direct ProductTerms fee-rule tests for the inclusive 100-rule/64-character boundaries and rejection of excess rules, overlong codes, sub-cent amounts, and null rule collections. [Targeted validation](../validation/e9-domain-tests.md#product-terms-validation--2026-10-29).
  - [x] Add fast Party synthetic-KYC approval/rejection state tests and DepositAccount balance/hold/lifecycle/rejected-capitalization tests in the existing CoreBanking.Tests project. [Party and Accounts validation](../validation/e9-domain-tests.md#fast-party-and-accounts-domain-tests--2026-10-31).
  - [x] Add fast Product and Accruals domain tests against the exposed pure surfaces; preserve the distinction between event application and persistence-bound command decisions. [Product and Accruals validation](../validation/e9-domain-tests.md#fast-product-and-accruals-domain-tests--2026-10-31).
  - [x] Add fast tests for the production Accounts transaction/lifecycle and Product publish-version preconditions by extracting only their state checks into internal pure functions over real aggregate values; directly test customer Party ownership against the production predicate. Keep Marten lookup, writes, transaction semantics and Party onboarding persistence in the existing integration suites. [Fast precondition validation](../validation/e9-domain-tests.md#fast-command-preconditions--2026-11-01).
- [x] Use deterministic clock, tenant fixtures and synthetic data builders; prohibit production credentials/secrets. Brad accepted the scoped fixture contract with its documented live-time/run-isolation exceptions on 2026-11-01; this does not claim all tests are wall-clock-free or production fact stamping is deterministic. [Accepted scope and exceptions](../validation/e9-domain-tests.md#deterministic-fixture-gate-reconciliation--2026-11-01).
  - [x] Reconcile the current fast/domain and command-precondition slice with the existing shared contract: fixed business inputs and injected-clock coverage are already present, with no concrete incidental fixture gap found. Brad's explicit acceptance of the documented live-time/run-isolation boundaries closes the scoped parent gate, not the broad E9-S1 requirement or a universal wall-clock-free claim. [Bounded audit](../validation/e9-domain-tests.md#deterministic-fixture-gate-reconciliation--2026-11-01).
  - [x] Injected-clock behavior and occurrence-derived business dates have deterministic focused coverage. [E5](../validation/e5-late-corrections.md#evidence).
  - [x] Existing tenant-scoped suites use fixture-provisioned banks and synthetic party, product, account and journal inputs; recorded runs are linked in the [E9 domain-test audit](../validation/e9-domain-tests.md#existing-domain-coverage-audit).
  - [x] Verify a shared deterministic fixture/data-builder and credential-safety contract across the complete E9 test corpus. The shared helper contract, fixture realm allowlist, audit scope and intentional live-time exceptions are recorded in the [E9 test audit](../validation/e9-domain-tests.md#shared-fixture-and-credential-safety-contract--2026-10-31).
  - [x] Use fixed synthetic IDs, timestamps, business dates and journal inputs for the Finance aggregate slice; no wall-clock reads, external services or credentials.
  - [x] Use a fixed business date and synthetic ProductTerms/fee-rule values for the product invariant slice; no infrastructure, external services or credentials.

E9-S1 is complete for Brad's accepted scope. Production Alba fixtures exercise
all five contexts (Accounts,
Party, Products, Finance and Accruals) with real JWT validation, isolated
persistence, representative persisted reads/workflows, and policy, tenant and
validation coverage for both banks. The combined five-context selector passed
44/44; the broader Party/Products/Accounts selector passed 108/108. External
transports are disabled in these in-process hosts, so no broker delivery is
inferred. The isolated Alba authorization host remains separate: it proves
anonymous denial, synthetic role decisions, tenant-route mismatch denial and
the actual Accounts aggregate-read path for an unknown account, but not
production JWT validation or persisted reads.

Fast tests cover the named Finance/GL invariants, Product terms and aggregate
state, Accruals calculations and batch reducers, Party KYC/eligibility state,
DepositAccount state, customer ownership, and extracted Accounts lifecycle
and Product publish-version preconditions. They do not replace Marten lookup,
commit, onboarding, product-term-definition or message-delivery integration
coverage. Brad accepted this finite fast-guard plus real-persistence
integration combination; it is not an exhaustive per-context inventory of
every business command decision, and passing counts alone do not prove every
rule is covered. The shared synthetic fixture contract and documented live
clock/run-isolation exceptions are also accepted. This does not require
separate per-context test projects, universal clock injection, a full
cross-product token/role/endpoint matrix, visual browser automation or licensed
CritterWatch operator actions. Queued HTTP responses are not completion
evidence; the persisted workflows and broker durability tests remain separate.

The post-`e17d8dc` Release build, full contract suite and current CI fast
selector passed with 0 build errors, 64/64 contracts and 123/123 fast tests
(17 existing NU1507 warnings). After Brad authorized repository-scoped process
cleanup, the current unfiltered Release regression completed **367/367**,
**0 failed/0 skipped/0 not executed**, in a **14m24.07s** TRX interval. The
earlier runtime blocker and one shared Accounts-health startup timeout are
historical; a 5/5 startup probe and the final unfiltered repeat passed without
code/test changes. See [authorized cleanup and completed accumulated
regression](../validation/e9-domain-tests.md#authorized-cleanup-and-completed-accumulated-regression--2026-11-01).
The older 341/341 result remains historical, not post-E17 evidence.

Existing Aspire `IdentityTokenTests` and `AccessPolicyTests` cover JWT
validation and endpoint authorization for both banks, with two successful
cold full-suite runs recorded under E11. The headless protocol-level
authorization-code login regression for both realms is covered; a visual
browser/UI test is not claimed. The shared fixture/data-builder and
credential-safety contract is recorded in the [E9 test
audit](../validation/e9-domain-tests.md#shared-fixture-and-credential-safety-contract--2026-10-31).
Timestamp replay and Finance projection lag/rebuild are substantiated by
E4/E6 evidence, not open. E9-S2 CI configuration and tracked retry/error-queue
coverage are recorded below and in the linked validation evidence. E8-S2
restart recovery is complete for its scoped acceptance criteria; paid
CritterWatch actions remain unverified.

**E9-S2 — Messaging and full Aspire integration tests.** *As a maintainer, I want to verify reliable cross-context flows with real persistence and broker behavior so that contracts and durability work together.* **Owner:** Tester · **Size:** XL

Acceptance criteria:
- Tracked-session tests verify message flow/outbox/inbox, retries, duplicate delivery and error-queue replay.
- Aspire integration test or Testcontainers test starts Postgres/Rabbit and validates the full walking skeleton.
- Cross-tenant tests prove same account identifiers map to isolated databases.

Tasks:
- [x] Add Wolverine tracked-session tests for `AccountOpened` to Finance, duplicate source-event handling, transient retry, and exhausted error-queue replay. [Tracked-session evidence](../validation/e9-domain-tests.md#e9-s2-tracked-retry-and-error-queue-replay--2026-10-31) covers the production Finance handler, real Marten persistence, durable local queues, exact envelope identity, and exactly-once journal state. This does not claim RabbitMQ publisher authentication or tracked cross-process delivery.
- [x] Use the pinned `Aspire.Hosting.Testing` 13.6.1 package and AppHost fixture/resource waits; E13/E14 builds and test runs verify the selected package/API path. This project does not use Testcontainers.
- [x] Add full-stack tests for one bank, then two tenants; assert no cross-database visibility.
- [x] Add test of read-only startup without `JASPERFX__LICENSEKEY`; avoid licensed operator-action assertions in CI.
- [x] Add CI commands for build, unit/contract tests, integration tests and AppHost smoke test with bounded runtime. [Workflow and static validation evidence](../../tests/CoreBanking.Tests/README.md#continuous-integration-e9-s2). GitHub Actions execution itself awaits push/PR; E8-S2 restart recovery is separately verified for its scoped acceptance criteria.
- [x] Complete the unfiltered `CoreBanking.Tests` Release regression and retain a completed report. Current accumulated post-E17 verification completed **367/367**, with **0 failed, 0 skipped, 0 not executed**, in a **14m24.07s** TRX interval. The exact command, completed report, authorized repository-only cleanup, initial startup failure and passing final repeat are recorded in [current E9 validation](../validation/e9-domain-tests.md#authorized-cleanup-and-completed-accumulated-regression--2026-11-01). The earlier **341/341**, **14m05s** result and month-end isolation fix remain [historical evidence](../validation/e9-domain-tests.md#final-unfiltered-release-regression--2026-11-01).

  **2026-10-31 follow-up:** The ordered restart → all eight Finance recovery cases → one demobank/auditor AccessPolicy reproduction passed 1/1, but the expanded restart/recovery/authorization/provenance selector reproduced Finance HTTP timeouts. Initial runs had 29/42 pass and 13 failures. The paired-snapshot run completed with 29 passed, 1 failed, and 12 diagnostic skips (not passes). Finance was Running/alive with fresh health 200 immediately after restart, but already Finished and unresponsive before the failing isolated harness was created; both pre- and post-disposal samples remained Finished. Thus that harness's disposal did not trigger this observed exit. The exit time/code and cause were unavailable; an earlier isolated replay harness completed in the interval, but causality is unproven. Temporary skip/snapshot instrumentation was removed. The permanent bounded Finance HTTP probe and post-lifecycle assertions remain; root cause and the unfiltered full-suite result were unresolved at this stage. See [post-restart HTTP lifecycle follow-up](../validation/e9-domain-tests.md#post-restart-http-lifecycle-follow-up--2026-10-31) and [paired Finance lifecycle snapshot](../validation/e9-domain-tests.md#paired-finance-lifecycle-snapshot--2026-10-31).

  **2026-11-01 exit-trace follow-up:** A completed 42-case expanded run captured the Finance replacement PID **22934** transitioning from Running to Finished with Aspire exit code **134** at **2026-11-01T06:34:19.441821Z**, while the preceding exhausted-error replay case was still in progress and well before harness disposal. Two narrower 9-case Finance runs reproduced the same transition during replay but passed 9/9, so process exit alone does not explain the expanded HTTP timeouts. Aspire's resource-log watch and completed-resource snapshot exposed no Finance lines (0 buffered lines), and the OS exit callback could not retrieve a second exit code; no terminating exception or lifecycle reason was available. This interim trace lacked a cause; the later managed exception evidence below identified the process-tree issue. See [Finance exit trace follow-up](../validation/e9-domain-tests.md#finance-exit-trace-follow-up--2026-11-01).
  **2026-11-01 terminating-exception follow-up:** A pre-start temporary managed-unhandled-exception observer captured replacement executable PID **13913** failing Kestrel startup with `IOException` → `AddressInUseException` → `SocketException` at **13:34:11.652723Z**. The original service executable **13833** remained orphaned and listening on the same assigned backend port after the test killed only its `dotnet run` launcher **13829**. This verifies a wrong-process restart, not a replay/disposal failure; the earlier 9/9 passes were masked by the original service. The test now kills the owned launcher's entire process tree and checks the Aspire resource/launcher around real Finance HTTP/projection recovery, including after exhausted-error replay. Temporary diagnostics were removed; no production change was made. See [terminating exception evidence](../validation/e9-domain-tests.md#finance-terminating-exception-and-process-tree-correction--2026-11-01).
  **Verified fix results:** The rebuilt narrow restart/replay selector completed **9/9, 0 failed, 0 skipped** in **2m33s**. The expanded restart/replay/AccessPolicy/ServiceProvenance selector completed **42/42, 0 failed, 0 skipped** in **5m15s**, with finalized TRX reports and all temporary diagnostics removed. Owned original and replacement launcher/service processes were gone after disposal; protected ports and Podman container inventory were clear. This resolved the targeted Finance runtime blocker; the unfiltered regression was still pending until the final run below.

  **Historical 2026-11-01 result:** The earlier unfiltered Release suite completed **341/341**, **0 failed, 0 skipped**, with a finalized TRX; the report and shared-fixture month-end isolation are documented in [E9 validation](../validation/e9-domain-tests.md#final-unfiltered-release-regression--2026-11-01).

  **Current accumulated result:** Post-E17 build/contracts/fast stages passed (**0 build errors/17 NU1507 warnings**, **64/64 contracts**, **123/123 fast**). Brad authorized stopping positively identified repository-only Aspire/Finance processes; no unrelated process or stored data was removed. One shared Accounts-health startup failure was followed by a passing **5/5** smoke probe and a final **unfiltered 367/367**, **0 failed/0 skipped/0 not executed**, **14m24.07s** run with a completed TRX. Owned runtime processes, ports, containers and volumes were clear after disposal; no fixture assertions or production code changed. The accumulated E9-S2 regression gate is closed. See [commands, failure history and cleanup](../validation/e9-domain-tests.md#authorized-cleanup-and-completed-accumulated-regression--2026-11-01). E9-S1 is also complete for Brad's subsequently accepted example scope; GitHub Actions execution is not claimed.

### E10 — Documentation and scripted demo

**E10-S1 — Clone/run guide and architecture documentation.** *As a new developer, I want clear prerequisites and one command to launch the synthetic bank so that I can explore the stack without manual infrastructure setup.* **Owner:** Docs · **Size:** M

Acceptance criteria:
- README documents SDK/container prerequisites, AppHost command, service map, synthetic-data boundary and optional license-key behavior.
- Architecture docs explain ownership, tenant DB mapping, event flow and message contracts.
- Setup never requires a real vendor credential.

Tasks:
- [x] Add repo `README.md` quick start with `dotnet run --project src/CoreBanking.AppHost` and expected URLs/resources.
  - [x] SDK/container prerequisites, direct AppHost command, dashboard and service URLs are documented in [Prerequisites and run](../../README.md#prerequisites-and-run).
  - [x] Implemented context/service ownership is mapped in the [context map](../architecture/core-banking-context-map.md#contexts-and-ownership).
- [x] Add [`docs/architecture/core-banking-context-map.md`](../architecture/core-banking-context-map.md) matching the implemented service, tenant, broker and hosting boundaries.
- [x] Verify/update [`docs/architecture/messaging.md`](../architecture/messaging.md) against implemented queues and contracts.
  - [x] Contract owners and producer/consumer routes are enumerated in the [matrix](../architecture/messaging.md#producerconsumer-matrix) and [topology](../architecture/messaging.md#exchange-and-queue-topology); checked against all five context `Program.cs` configurations.
  - [x] Exception-specific retry/error-queue wording now matches the [Accounts](../../src/CoreBanking.Accounts.Service/Program.cs), [Finance](../../src/CoreBanking.Finance.Service/Program.cs), [Accruals](../../src/CoreBanking.Accruals.Service/Program.cs), [Party](../../src/CoreBanking.Party.Service/Program.cs), and [Products](../../src/CoreBanking.Products.Service/Program.cs) policies; the guide does not claim EOD orchestrates Accruals.
- [x] Document `global.json`/package pins, tenant provisioning, migrations and reset/cleanup workflow.
  - [x] SDK and central package pins are linked from the [README resource seams](../../README.md#resource-and-implementation-seams) to [`global.json`](../../global.json) and [`Directory.Packages.props`](../../Directory.Packages.props).
  - [x] The shared two-bank registry, per-context databases and static provisioning boundary are documented in [tenant provisioning](../../README.md#two-bank-tenancy-and-local-provisioning) and the [context map](../architecture/core-banking-context-map.md#persistence-and-tenant-boundary).
  - [x] Startup schema/message-storage setup and safe, specific-container cleanup are documented in [resource seams](../../README.md#resource-and-implementation-seams) and [reset and cleanup](../../README.md#reset-and-cleanup).
- [x] Add explicit synthetic-only/no-regulatory-compliance disclaimer, optional `JASPERFX__LICENSEKEY` guidance, and a demo-only credential/role matrix with instructions to rotate/remove local realm data.
  - [x] Synthetic-only and no-compliance guarantees appear in the [README introduction](../../README.md); keyless read-only monitoring and optional license configuration are in [resource seams](../../README.md#resource-and-implementation-seams).
  - [x] Public disposable identities, role permissions and the detailed fixture inventory are linked from [local-only identities](../../README.md#local-only-identities) and the [authorization matrix](../../README.md#synthetic-account-to-journal-demo); password rotation and local realm-data removal are described in [reset and cleanup](../../README.md#reset-and-cleanup).
- [x] Explain Keycloak initial import semantics (top-level exports only, existing realm skipped, no reconciliation) and disposable volume reset/update procedure.
  - [x] Import scope, existing-realm skip/no-reconciliation behavior, and the clean disposable reset/update flow are documented in [reset and cleanup](../../README.md#reset-and-cleanup) and match the AppHost's [realm-import composition](../../src/CoreBanking.AppHost/Program.cs).

**E10-S2 — Deterministic walkthrough scripts.** *As a presenter, I want scripts for onboarding, EOD close and temporal queries so that demos are reproducible.* **Owner:** Docs · **Size:** M

Acceptance criteria:
- Scripts create synthetic bank/party/product/account state, run EOD/month-end, query as-of balance, and demonstrate failure/recovery.
- Expected API responses, events, queue activity and projection watermarks are listed.
- Reset/re-run produces the same logical outcomes without duplicate postings.

Tasks:
- [x] Add [`scripts/demo/01-open-account.http`](../../scripts/demo/01-open-account.http) requests and [expected result notes](../../scripts/demo/01-open-account.md).
  - This request file was statically checked before the separate direct runtime validation recorded below.
- [x] Add [`scripts/demo/02-end-of-day.http`](../../scripts/demo/02-end-of-day.http) and [response-gated EOD/accrual notes](../../scripts/demo/02-end-of-day.md) separating Finance job acceptance/audit from the Accruals daily run and its projection evidence.
  - This request file was statically checked before its separate direct runtime validation recorded below.
- [x] Add the [month-end capitalization/close request script](../../scripts/demo/05-month-end-close.http) and [response-gated presenter notes](../../scripts/demo/05-month-end-close.md). The script uses the Development-only operations-authorized explicit-date trigger, then the existing Finance close, period, and trial-balance routes. Its worked example is a one-day period ending on month-end; a longer accounting period requires daily completion receipts for every date and expected product/version/currency.
  - Verified integration evidence: `dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --filter 'FullyQualifiedName~MonthEndCapitalizationTests|FullyQualifiedName~FinancePeriodStatementTests'` passed **3 passed, 0 failed, 0 skipped** in 31 seconds. [`MonthEndCapitalizationTests`](../../tests/CoreBanking.Tests/MonthEndCapitalizationTests.cs) covers USD/CAD/EUR daily completion receipts, explicit-date month-end acceptance, account capitalization, shared date-derived period IDs on Finance receipts, replay idempotency, Finance close, fresh trial-balance projection/watermarks, and balanced currencies; it also checks empty-currency receipts for HarborCU. [`FinancePeriodStatementTests`](../../tests/CoreBanking.Tests/FinancePeriodStatementTests.cs) covers the close receipt/projection gates.
  - This integration-test evidence is separate from the direct manual run in [the E10 month-end report](../validation/e10-month-end-walkthrough.md); neither is browser/UI validation.
- [x] Add [`scripts/demo/03-as-of-and-recovery.http`](../../scripts/demo/03-as-of-and-recovery.http) and [response-gated recorded-time/retry notes](../../scripts/demo/03-as-of-and-recovery.md), distinguishing event `Timestamp` from business date and documenting the default-off, separately armed Development retry. The stable-key replay check was added after direct runtime validation. Runtime evidence: [E10 as-of and recovery walkthrough](../validation/e10-as-of-and-recovery-walkthrough.md).
- [x] Add [`scripts/demo/reset.md`](../../scripts/demo/reset.md) with logical rerun guidance preferred over destructive reset, and local AppHost ownership/volume safeguards. Static review only; no reset or runtime validation was performed.
- [x] Validate each of the five documented HTTP walkthroughs from its own clean, validation-owned AppHost start, with direct HTTP and relevant event/projection evidence (not a test proxy). This aggregate gate is scoped to the five walkthroughs, not browser PKCE, the full authorization/token-negative matrix, or in-flight service-restart recovery.
  - 2026-10-30: Executed [`01-open-account`](../validation/e10-first-account-walkthrough.md) against a newly started validation-owned AppHost with fresh session-lifetime data. Direct HTTP, account and Finance event rows, onboarding/catalog gates, and balance projection passed. Corrected its Accounts route to the implemented claim-resolved `POST /api/accounts`.
  - 2026-10-31: Executed [`02-end-of-day`](../validation/e10-end-of-day-walkthrough.md) against a separate fresh validation-owned AppHost. `03-as-of-and-recovery`, `04-sign-in-and-authorization`, `05-month-end-close`, the full authorization/tenant matrix, and CritterWatch navigation remained unvalidated at that point.
  - 2026-10-31: Subsequently executed [`03-as-of-and-recovery`](../validation/e10-as-of-and-recovery-walkthrough.md) against a separate fresh validation-owned AppHost. The recorded-time query, retry, and stable-key replay gates passed; `04-sign-in-and-authorization`, `05-month-end-close`, the full authorization/tenant matrix, and CritterWatch navigation remained open at that point.
  - 2026-10-31: Executed [`04-sign-in-and-authorization`](../validation/e10-authorization-walkthrough.md) against a separate validation-owned AppHost. The documented account-read/opening, auditor-only trial-balance, customer ownership, cross-bank, and ops-only EOD role gates passed. `05-month-end-close` and CritterWatch navigation remained unvalidated at that point.
  - 2026-10-31, 14:47–14:54 EDT: Re-ran [`04-sign-in-and-authorization`](../validation/e10-authorization-walkthrough.md) after explicitly confirming ports `18080–18087` and `15888`, AppHost/DCP processes, `podman ps -a`, and `podman volume ls` were clear. All 25 direct HTTP gates passed on the newly started AppHost; a read-only query also verified the selected raw EOD event headers without emitting subject values. This resolves the earlier run's incomplete pre-start inventory and header-evidence gaps.
  - 2026-10-31: Executed [`05-month-end-close`](../validation/e10-month-end-walkthrough.md) against a separately started validation-owned AppHost with empty pre-start listeners, containers, and volumes. Direct daily/month-end/close HTTP requests, account events and projections, shared-ID currency receipts, handled stable-key replay envelopes, balanced Finance journals/trial balance, and close watermarks passed.
  - Scope note: all five documented HTTP walkthroughs now have separate clean-start direct evidence, and CritterWatch navigation is recorded separately below. The earlier authorization run's incomplete inventory is historical and is superseded by the rerun above. The full token-negative/provenance and authorization/tenant matrices, plus visual browser/UI validation, remain outside this documented-walkthrough aggregate. Headless authorization-code/PKCE is covered by E9-S1, and in-flight Finance restart recovery is separately verified by E8-S2. These separate checks are not prerequisites for the documented-walkthrough aggregate.
- [x] Runtime-validate EOD/accrual and failure/recovery behavior without duplicate postings.
  - 2026-10-31: Executed [`02-end-of-day`](../validation/e10-end-of-day-walkthrough.md) against a fresh validation-owned AppHost using direct HTTP plus read-only event/receipt queries. Finance acceptance/audit, the separate daily accrual, account and Finance events, durable completion receipt, current balanced projection, and unchanged replay counts passed. EOD `EndOfDayRunStarted` is acceptance/audit only, not multi-stage completion. The recovery walkthrough remained pending at that point; see the subsequent result below.
  - 2026-10-31: Executed [`03-as-of-and-recovery`](../validation/e10-as-of-and-recovery-walkthrough.md) against a separate fresh validation-owned AppHost. Direct event-timestamp/balance comparison, one-shot pre-write failure followed by successful retry, same-key replay, six batch events, one account accrual, one balanced Finance journal, and current projection passed. No in-flight restart recovery is claimed; the aggregate walkthrough checkbox remained open at that point.
- [x] Capture verified CritterWatch navigation steps.
  - 2026-10-31: Verified local UI navigation for Finance service status, message stores, static tenant databases, message endpoints and routing explanation, event streams/projections, document-store configuration, and read-only dead-letter status. See [CritterWatch navigation evidence](../validation/e10-critterwatch-navigation.md). The fresh validation store had no business event streams; zero/idle UI results are not evidence about the separately validated walkthrough runs.
- [x] Add and runtime-validate the [response-gated sign-in/authorization requests](../../scripts/demo/04-sign-in-and-authorization.http) and [presenter notes](../../scripts/demo/04-sign-in-and-authorization.md) against routes, policies, README role matrix, and seeded roles. Direct HTTP and selected raw event-header evidence is in [the authorization walkthrough](../validation/e10-authorization-walkthrough.md).
- [x] Validate the documented account-role subset, customer-owned-account behavior, cross-bank denial, and EOD service-identity audit gate against a validation-owned AppHost; retain runtime evidence separately in [the authorization walkthrough](../validation/e10-authorization-walkthrough.md). The 25-request role slice, clean pre-start inventory, and selected raw EOD event-header assertions passed. This does not claim the full authorization/token-negative matrix.

## Definition of Done

- [x] Resolve the package/API compatibility markers for the exercised baseline; exact pins, resolved graphs, direct source/API use, test counts, and version boundaries are recorded in [E15 compatibility gates](../validation/e15-compatibility-gates.md). This does not claim compatibility with untested package lines.
- [x] `dotnet run --project src/CoreBanking.AppHost` starts PostgreSQL, RabbitMQ, Keycloak, all five context services and CritterWatchConsole; readiness was green before direct demo requests in the [first-account](../validation/e10-first-account-walkthrough.md), [EOD](../validation/e10-end-of-day-walkthrough.md), [as-of/recovery](../validation/e10-as-of-and-recovery-walkthrough.md), [authorization](../validation/e10-authorization-walkthrough.md), and [month-end](../validation/e10-month-end-walkthrough.md) walkthroughs.
- [x] The walking skeleton and accepted vertical slices run with synthetic tenant/data; context-owned tenant databases and cross-bank isolation are covered by the [E0 account-to-journal evidence](../validation/e0-backend-slice.md), [E6 tenant-specific projection evidence](../validation/e6-finance-recovery.md#e6-s2-captured-statement-snapshots-and-independent-lag), and [accepted E9 scope](../validation/e9-domain-tests.md#accepted-e9-s1-example-scope--2026-11-01).
- [x] Representative issuer, role, customer-ownership, cross-bank, service-provenance, and broker-publisher checks fail closed in the [authorization walkthrough](../validation/e10-authorization-walkthrough.md) and [identity validation](../validation/e11-identity.md#verification).
- [ ] The exhaustive issuer/audience/lifetime/role/route/tenant and forged-provenance matrix, with no-write assertions for every combination, remains unverified. E9's accepted example scope does not close this explicit aggregate check; retain it open.
- [x] Selected event audit evidence records actor, issuer, tenant, correlation/causation and distinct service/initiator provenance without persisting bearer tokens; see [E0 event metadata](../validation/e0-backend-slice.md#finance-consumption-and-storage), [E10 authorization event headers](../validation/e10-authorization-walkthrough.md#raw-event-header-evidence), and [E11 identity verification](../validation/e11-identity.md#verification).
- [x] In the accepted flows, prior facts remain available, product terms are versioned/snapshotted, recorded-time as-of balances are reproducible, stable-key EOD/month-end reruns do not duplicate postings, and demonstrated GL journals balance by tenant/currency; see [E10 as-of/recovery](../validation/e10-as-of-and-recovery-walkthrough.md), [E10 month-end](../validation/e10-month-end-walkthrough.md), and [E9 accepted scope](../validation/e9-domain-tests.md#accepted-e9-s1-example-scope--2026-11-01).
- [x] Durable inbox/outbox, transaction application, retry/error storage and replay are validated without Rabbit-native DLX; see the [E7 durability contract and validation](../validation/e7-durability.md) and [E9 accumulated regression](../validation/e9-domain-tests.md#authorized-cleanup-and-completed-accumulated-regression--2026-11-01).
- [x] CritterWatch sample wiring and its separate store are verified; read-only local monitoring works without a license key. The keyless smoke and navigation evidence is in [E0 platform smoke](../validation/e0-platform-smoke.md) and [E10 CritterWatch navigation](../validation/e10-critterwatch-navigation.md); licensed operator actions were not used.
- [x] Current contract, fast, full Release, production Alba/HTTP, projection/recovery and tenant-database tests passed, and each documented HTTP walkthrough has separate clean-start direct evidence. See the [final E9 regression and selectors](../validation/e9-domain-tests.md#authorized-cleanup-and-completed-accumulated-regression--2026-11-01), plus [first-account](../validation/e10-first-account-walkthrough.md), [EOD](../validation/e10-end-of-day-walkthrough.md), [as-of/recovery](../validation/e10-as-of-and-recovery-walkthrough.md), [authorization](../validation/e10-authorization-walkthrough.md), and [month-end](../validation/e10-month-end-walkthrough.md) records. This is local execution, not a GitHub Actions run.
- [x] Documentation labels KYC, identities, balances, data and rails as synthetic/simulated and avoids unsupported compliance claims; see the [proposal safety boundary](../proposals/05-core-banking.md), [README](../../README.md), and [demo scripts](../../scripts/demo/).

## Risk register

| Risk | Impact | Mitigation / owner |
|---|---|---|
| Tenant routing or message metadata crosses bank boundary | Critical data-isolation failure | Resolve tenant from validated allowlisted issuer, require issuer/route/claim/envelope equality, fail closed; automated HTTP and Rabbit isolation tests. **Backend / Tester** |
| Forged actor headers, bad JWT issuer/audience, or overbroad roles permit unauthorized banking action | Unauthorized cross-tenant or financial operation | Validate named-scheme JWTs, map exact validated issuers to canonical tenants, treat relayed identity headers as audit-only, apply least-privilege endpoint/service-handler policies, and test forged/expired/wrong-audience/cross-tenant cases. **Architect / Backend / Tester** |
| Keycloak issuer URL does not align between Aspire containers and browser/client | Login callback failure or incorrect issuer validation | E11 verified discovery/token/API Authority and browser callback alignment for both local realms; preserve the fixed public issuer. A future containerized API needs reachable metadata/backchannel configuration while retaining the public `ValidIssuer`. **Platform / Tester** |
| Keycloak startup import is mistaken for realm reconciliation | Edited realm fixtures silently fail to update persistent dev data | Use top-level JSON exports; document first-import semantics, skipped existing realms, ignored subfolders, and explicit disposable volume reset/import-update workflow. **Platform / Docs** |
| Keycloak Aspire preview integration/version compatibility | Local clone-and-run identity bootstrap breaks | The exact `13.6.1-preview.1.26506.6` packages and Keycloak `26.6.4` image are pinned and exercised by E0/E11; packages remain preview, and a future stable migration still needs its own compatibility check. **Platform** |
| Identity token/actor metadata leaks through Rabbit logs, event data, or CritterWatch | Sensitive credentials/claims exposed | Relay only username and an explicit allowlist of audit headers; do not forward tokens or full claims, treat headers as non-authoritative context, redact logs, persist only privacy-reviewed actor identifiers, and restrict CritterWatch explorer access. **Backend / Platform** |
| Duplicate EOD run credits interest or duplicates GL | Incorrect account/financial state | Stable run/source-event keys, unique constraints, durable inbox, replay tests and explicit calculation version. **Backend / Tester** |
| Concurrent account debits overdraw funds | Broken ledger invariant | Marten `FetchForWriting` and sequential balance checks are implemented; concurrent available-funds safety has not been demonstrated. Brad accepted this example limitation on 2026-11-03 and directed the team to move on without race testing. No concurrent-safety guarantee is claimed. **Architect / Backend** |
| Product rate/effective date or business-date semantics ambiguous | Unreproducible accrual/as-of state | The synthetic recurring dispatch runs at 17:00 New York time and assigns its occurrence date; this is not enforcement of a legal cutoff. Effective versus recorded time, immutable terms, rounding and late-correction behavior have sample evidence; holidays and bank-specific legal rules are not claimed. **Architect / Backend** |
| Scheduler durability/cancel semantics differ by version | Missed/duplicate close or stale hold expiry | The sample uses durable recurring schedules with stable business/run keys; E13 explicitly overrides the 6.56 short-recurrence timer in the two-minute restart test. One-shot `ScheduleAsync`, cancellation, replacement and hold-expiry behavior are not implemented or claimed. **Platform / Tester** |
| Rabbit topology/error policy misconfigured | Work dropped, stuck, or routed incorrectly | E7 and the broker tests verify the selected named queues, durable inbox/outbox, database error storage and replay policy with Rabbit-native DLX disabled. This is a sample policy, not a universal DLX limitation; broker outage/load behavior is not claimed. **Platform / Backend** |
| Tenant or Wolverine master DB missing at startup | Store mapping/message storage unavailable | Provision tenant and per-service master DBs first; use explicit registry, `MainDatabaseConnectionString`, `AddResourceSetupOnStartup()` and `WaitFor()`; test startup failure/recovery. **Platform** |
| CritterWatch license/package/config prevents local run | Observability demo blocked | E13 verifies CritterWatch 1.1.1 with the exercised Wolverine/Marten baseline; a keyless read-only console works, while licensed actions remain untested. **Platform / Docs** |
| Financial vocabulary implies production/regulatory readiness | Unsafe user expectations | Synthetic-only fixture and explicit disclaimer in UI, docs and scripts; no real vendors/funds. **Docs / Architect** |
| As-of replay or async projections slow/stale across tenant DBs | Poor latency/incomplete reporting | The sample labels recorded-time separately from business date, registers async daemons, and has E6/E13 per-tenant lag/rebuild and direct progression evidence. Production clustering and general latency guarantees are not claimed. **Backend** |

## Open questions / verification gates

1. **Business date and recurring dispatch — sample behavior evidenced; legal cutoff is not enforced.** `AccrualDemoPolicy` names New York time, a 17:00 local dispatch, and every calendar day with no holiday adjustment. The cron schedules daily work at that local time and uses the occurrence's local date; tests cover DST/weekend/month-end mapping. This is not a guard that rejects a manually submitted accrual before 17:00. Accrual tests cover Actual/365 and Actual/360; E10 separates business date from Marten recorded time. No bank-specific holiday/cutoff, full cutoff-enforcement matrix, or legal period-reopen policy is claimed; see [E15](../validation/e15-compatibility-gates.md#acceptance-questions-and-evidence).
2. **Recurring versus one-shot scheduling — recurring sample path supported; one-shot lifecycle not claimed.** E13 documents Wolverine 6.56.0's under-15-minute recurrence timer default and the test-only `.UseScheduledMessages()` override in `AccrualScheduleRestartTests`. Daily/month-end gaps remain day-scale. The restart test covers its explicit scheduled-message path; no production `ScheduleAsync`, cancellation, replacement, or hold-expiry behavior is evidenced. Do not infer persistence or cancel semantics from `ScheduleAsync` alone.
3. **Account concurrency — accepted example limitation, not an original aggregate check.** Source uses Marten `FetchForWriting<DepositAccount>` and sequential tests validate balance/hold rules, but concurrent available-funds safety has not been demonstrated. On 2026-11-03 Brad directed the team to document this limitation and move on without competing-withdrawal or hold-versus-withdrawal race testing. No concurrent-safety guarantee is claimed.
4. **Rabbit topology/dead-letter policy — resolved for the sample configuration.** Service code names queues, enables durable inbox/outbox, disables native Rabbit DLX, and uses Wolverine's PostgreSQL error storage. E7 and `BrokerDurabilityTests` verify retry exhaustion, replay, and one journal after replay/duplicate delivery. Native DLX is not universally unsupported; broker outage, load, and production ACL behavior are not claimed.
5. **Async projection operations — supported for the exercised local tenant databases.** Services configure async daemons; E6/E13 show per-tenant progression, lag/rebuild, and four healthy Finance rows with database identifiers. Multi-node production distribution and every failure/readiness mode are not claimed.
6. **CritterWatch console versions — resolved.** `CritterWatch` / `Wolverine.CritterWatch` are 1.1.1; `WolverineFx.RabbitMQ` and the coherent Wolverine baseline are 6.56.0; Marten is 9.57.0. E13 verified published metadata, resolved runtime graphs, build/tests, and local read-only monitoring. Wolverine 6.56.0 is a verified baseline, not a claim that later versions are prohibited.
7. **Testing stack — resolved for the local suite.** Alba 8.5.3, Aspire.Hosting.Testing 13.6.1, Microsoft.NET.Test.Sdk 17.14.1, xunit.v3 3.2.2, and xunit.runner.visualstudio 3.1.5 are centrally pinned and exercised. E13/E14 record exact results; no GitHub Actions run is claimed.
8. **Keycloak/Aspire preview and image — verified for the pinned local topology; preview status remains.** Both Aspire Keycloak packages are `13.6.1-preview.1.26506.6`; the AppHost pins Keycloak `26.6.4`. E0/E11 prove imports, APIs, and runtime behavior; do not describe the packages as stable or imply a future stable upgrade is tested.
9. **Issuer and browser address alignment — resolved for host-process local development.** E11 observed exact discovery issuer, token `iss`, named Authority, callback exchange, and successful browser PKCE login for both realms. It does not verify APIs running in containers with separate metadata/backchannel addresses; retain the explicit local-only URL boundary.
10. **Rabbit publisher trust and user delegation — selected trust boundary supported; stronger human delegation is accepted out of scope.** E11 uses RabbitMQ-validated AMQP `user_id` and distinct local service credentials; E7/E9 cover producer/tenant and forged-header behavior. Relayed actor headers remain audit context only. No signed human delegation/token exchange is implemented or claimed.
11. **Identity audit metadata and retention — selected metadata supported; production retention is out of scope.** Marten username/correlation/causation/header metadata is enabled and selected event evidence records actor, issuer, tenant, correlation/causation, and service/initiator provenance without bearer tokens (E0/E10/E11). No production retention, access-review, privacy, or deletion policy is defined or tested.

See [E15 compatibility gates](../validation/e15-compatibility-gates.md) for the claim-by-claim package/API, source, test, runtime, and boundary evidence.

## Demo-readiness checklist

- [x] A fresh local clone at committed HEAD `5e4ecda6cd982868cf1910946314fe1444d7f8d6` completed the documented build and AppHost run, with all nine readiness probes returning HTTP 200. This is not a GitHub fresh pull, reused existing host NuGet/container-image caches, and CritterWatch was not all-green; see [E12 fresh-clone smoke](../validation/e12-fresh-clone-smoke.md).
- [x] Keycloak imports the `demobank` and `harborcu` fixtures with disposable users/roles and no manual realm setup; see [E0 platform smoke](../validation/e0-platform-smoke.md) and the [E11 fixture contract](../validation/e11-identity.md#fixture-contract).
- [x] One AppHost command starts PostgreSQL, RabbitMQ, all five business services and CritterWatchConsole; readiness was verified before HTTP requests in the [first-account](../validation/e10-first-account-walkthrough.md#runtime-and-data-provenance), [EOD](../validation/e10-end-of-day-walkthrough.md#runtime-and-data-provenance), [as-of/recovery](../validation/e10-as-of-and-recovery-walkthrough.md#runtime-and-data-provenance), [authorization](../validation/e10-authorization-walkthrough.md#runtime-and-data-provenance), and [month-end](../validation/e10-month-end-walkthrough.md#runtime-and-identity-handling) walkthroughs.
- [x] The actual `demobank` synthetic tenant has a published product and eligible synthetic party; `harborcu` is the separately provisioned second test tenant. No real identity data is seeded. See the [first-account walkthrough](../validation/e10-first-account-walkthrough.md#direct-walkthrough-evidence) and [authorization walkthrough](../validation/e10-authorization-walkthrough.md#synthetic-prerequisites).
- [x] Account opening records the product terms snapshot and a balanced initial GL journal; the tenant-scoped `Idempotency-Key` contract returns the original account without another stream on same-key replay. See [E3 product validation](../validation/e3-products.md#validation-evidence), [E4 account evidence](../validation/e4-accounts.md#evidence), the [first-account walkthrough](../validation/e10-first-account-walkthrough.md#direct-walkthrough-evidence), and [HTTP idempotency tests](../../tests/CoreBanking.Tests/HttpIdempotencyTests.cs).
- [x] Freeze/unfreeze lifecycle transitions are covered by account tests; see [E4 account evidence](../validation/e4-accounts.md#demonstrated-behavior).
- [x] Recorded-time `asOfTimestamp` is demonstrated over direct HTTP with the persisted-event boundary, a separate business-effective date, and projection watermarks; see the [E10 as-of walkthrough](../validation/e10-as-of-and-recovery-walkthrough.md#synthetic-prerequisite-and-recorded-time-evidence).
- [x] The walkthroughs use explicit business dates and stable run keys; recurring dates are occurrence-derived, and replay checks show no duplicate postings. This is not a frozen demo clock: accepted live-time exceptions are documented in [E5](../validation/e5-late-corrections.md#evidence), [E10 EOD](../validation/e10-end-of-day-walkthrough.md), and [E10 month-end](../validation/e10-month-end-walkthrough.md).
- [x] Async projection freshness/lag and rebuild behavior are covered by tests; direct month-end evidence shows current, balanced per-currency trial balances and close watermarks, while statement snapshots carry period/revision watermarks. See [E6 statement and lag evidence](../validation/e6-finance-recovery.md#e6-s2-captured-statement-snapshots-and-independent-lag) and the [E10 month-end walkthrough](../validation/e10-month-end-walkthrough.md#stable-key-replay-and-close).
- [x] Injected accrual failure/retry and stable-key replay, plus in-flight Finance restart recovery, complete without duplicate posting; see [E10 recovery](../validation/e10-as-of-and-recovery-walkthrough.md#one-shot-fault-recovery-and-stable-key-replay) and [E8 restart verification](../validation/e8-critterwatch.md#in-flight-restart-verification-2026-10-31).
- [x] A controlled Finance failure and automatic recovery are visible through the keyless CritterWatch conversation API: the same envelope has an `Error` / `DevelopmentDemoFaultException` hop followed by `Ok`, with exact job/event/correlation evidence and a browser screenshot. This is historical detail observable after recovery, not a native live pre-recovery error badge or a dead letter. See [E14 observation and limitations](../validation/e14-visible-recovery-demo.md#critterwatch-observation-and-limitations).
- [x] The same synthetic account/product identifiers are exercised in both bank tenant databases, and cross-bank access is denied; see [E6 tenant isolation](../validation/e6-finance-recovery.md#e6-s2-captured-statement-snapshots-and-independent-lag) and the [E10 authorization walkthrough](../validation/e10-authorization-walkthrough.md#direct-request-results).
- [x] Representative valid-role, ownership, cross-bank, wrong-audience, tenant-mismatch and broker-provenance cases are tested and rejected without unauthorized business writes; see [E10 authorization](../validation/e10-authorization-walkthrough.md) and [E11 identity verification](../validation/e11-identity.md#verification).
- [ ] The full negative identity/authorization cross-product across issuer, audience, lifetime, role, route, tenant and forged-provenance cases remains unverified; see the [accepted E9 limits](../validation/e9-domain-tests.md#accepted-e9-s1-example-scope--2026-11-01).
- [x] The EOD service uses its bank-scoped client identity and retains separate initiating-actor provenance in Finance audit metadata; see [E10 raw event headers](../validation/e10-authorization-walkthrough.md#raw-event-header-evidence) and [E11 identity verification](../validation/e11-identity.md#verification).
- [x] The demo states that this is a synthetic teaching example, not a bank, KYC service, ledger for real funds, or compliance implementation; see the [proposal safety boundary](../proposals/05-core-banking.md), [README](../../README.md), and [demo notes](../../scripts/demo/).
- [x] Read-only CritterWatch works without `JASPERFX__LICENSEKEY`, and the repository documents secure configuration without checking in a license key; see [E0 platform smoke](../validation/e0-platform-smoke.md), [E10 navigation](../validation/e10-critterwatch-navigation.md), and [the implementation-plan license note](#pinned-version-checklist-resolve-before-e0-exits). Paid/licensed actions are not claimed.

## Aggregate reconciliation disposition

The original aggregate contains **28 explicit checks**: 11 Definition of Done checks and 17 demo-readiness checks. **26 are supported; 2 exhaustive identity-matrix checks remain open.** Do not treat the E9 accepted example scope as acceptance-by-exclusion or alter this denominator without Brad's approval.

1. **Definition of Done — exhaustive identity matrix:** execute and record the full issuer/audience/lifetime/role/route/tenant/provenance negative matrix with no-write assertions; currently unverified. E9 covers representative cases, not this cross-product.
2. **Demo readiness — full negative identity matrix:** remains open for the same unverified matrix; do not mark complete based on the accepted E9 example scope.

The visible-failure gate is supported by E14's exact Error-to-Ok conversation
detail, not its aggregate pending-inbox screenshot or blank handler metric.
A native live pre-recovery error badge and the internal cause of the blank
metrics remain unverified; neither is claimed by this scoped acceptance.

Concurrent available-funds safety has not been demonstrated; Brad accepted this example limitation and directed the team to move on without race testing, as recorded in [E15](../validation/e15-compatibility-gates.md). It is not included in the original 28 checks. Optional/unclaimed evidence that is deliberately **not counted** as a required open gate includes a GitHub Actions run, visual banking-UI automation (there is no banking UI), licensed CritterWatch operator actions, real banking/KYC rails, and production/compliance readiness.
