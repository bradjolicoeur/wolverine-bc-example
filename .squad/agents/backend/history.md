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

## 2026-10-19 — E0 synthetic account-to-journal slice

- Implemented authorized Wolverine HTTP POST /api/accounts and tenant-scoped GET; BankTenantRegistry binds exact issuer + tenant_id=demobank and requires authenticated subject/display actor; Teller policy gates creation.
- Accounts domain AccountOpened is distinct from Contracts.AccountOpened v1. Wolverine MartenOps.StartStream and PublishAsync use automatic transactional Marten outbox. Explicit accounts.events -> finance.account-opened durable routing; existing monitoring queues unchanged.
- Finance validates tenant/publisher/actor context and writes one GLJournalTransaction stream per account UUID with two balanced signed USD lines. Same-envelope and fresh-envelope replay both produced no duplicate journal; tenant inbox showed3 Handled messages for2 accounts.
- Marten event metadata must explicitly enable UserNameEnabled as well as headers/correlation/causation; set LastModifiedBy and allowlisted actor/actor_id/issuer/tenant/publisher headers. HTTP request TraceIdentifier is Accounts causation; Finance uses source-envelope UUID. Never propagate bearer tokens.
- Exact pinned APIs verified against full Wolverine/Marten LLM docs, installed XML docs, build and live AppHost. DeliveryOptions.Headers is read-only: initialize its collection instead of assigning a dictionary. HTTP TenantId.IsClaimTypeNamed("tenant_id") selects the generated tenant session after authorization.
- Live Podman checks: POST201, GET200, anonymous401, auditor403, signed unknown-tenant403, invalid amount400, missing404. mt_events user_name=teller1 and matching Accounts/Finance correlations; Finance signed lines sum0. Full build0 warnings/errors, isolated registry4 tests pass; Tester owns full automated suite.
- RabbitMQ4.3 forbids nonexclusive transient queues by default; validation capture queue must be durable and explicitly deleted. Management publish with same then new native message_id tested both transport and business dedupe.
- AppHost untouched. All own runtime processes/containers stopped before Tester handoff. Evidence docs/validation/e0-backend-slice.md; decision inbox/backend-e0-slice.md. Demo shared Rabbit credentials and headers are a trusted-local audit boundary, not signed human delegation/per-service publisher ACL proof.

- Final Tester confirmation: full Aspire suite passed18/18, skipped0, failed0 (~20s), build0warnings/errors. Final Accounts and Finance actor_id/username/causation/correlation metadata verified (cross-context correlation matches; no bearer token). Pure Finance imbalance and context-mismatch tests included. Aspire testing must set DcpPublisher:RandomizePorts=false for the fixed local Keycloak issuer/Authority topology; Tester owns runtime cleanup.

### Cold-start schema regression fixed (2026-10-19)
Coordinator fresh runs exposed Finance mt_events42P01 before the first write. AddResourceSetupOnStartup alone did not eagerly build the unregistered event schema. Both contexts now explicitly Events.AddEventType<internal event>() and chain ApplyAllDatabaseChangesOnStartup before IntegrateWithWolverine. Marten docs/installed XML verify migration of all mapped tenant DBs before application startup. Kept strict Finance poll (no42P01 swallowing), coordinated with Tester. Three consecutive cold full Aspire suites each18/18 passed, failed0/skipped0 (~19s each); build0warnings/errors. podman ps-a empty between/after runs, no lingering AppHost/service/DCP processes. Evidence appended docs/validation/e0-backend-slice.md; README updated. No AppHost/test edits or commit.

### 2026-10-19 — Endpoint-per-file directive implemented
- Accounts now uses Features/OpenAccount.cs (request/response/Before validator/handler), Features/GetAccount.cs (response/handler), Features/Ping.cs (response/existing Minimal API mapping). Finance diagnostics moved from Program to Features/GetJournalDiagnostics.cs; existing AccountOpenedHandler remains one-per-file. Domain aggregates/events and shared Contracts remain separate.
- Program files compose only; routes, success JSON, auth, defaults and Development-only behavior preserved. Explicit response DTOs prevent exposing aggregates as API contracts.
- Built-in Wolverine Before convention verified against official full guide. Invalid amount/currency now returns400 ValidationProblemDetails, field-keyed errors, application/problem+json. Null/invalid three-uppercase-letter code rejected; USD-only restriction retained, zero default still accepted. No FluentValidation/package changes.
- Eight added strict authenticated validation cases assert problem status/content/errors and unchanged mt_events count. TestContext cancellation token avoids xUnit1051 warnings.
- Full solution build0warnings/errors; full Podman Aspire suite26/26 passed, failed0/skipped0 (~20s). Tester coordinated; all containers/service/DCP processes stopped, scratch deleted. README/plan convention note + validation evidence + inbox/backend-endpoint-per-file.md recorded. No AppHost edits or commit.

### 2026-10-19 — E1 two-bank tenancy complete
- Added harborcu bank/realm with teller2/auditor2; shared immutable DevelopmentBanks manifest covers canonical id, realm, issuer, context connection resource names and service client. AppHost now provisions4 business DBs+2 masters+console and validates primary realm/client exports before resources; each service requires full own-context connection config and exact expected database names. AppHost changes authorized for this epic.
- New shared BankTenant/TenantDatabaseRegistry plus per-service Persistence/MartenConfiguration map all tenants and apply schema at startup. Configure methods reused by live reapplication tests prevent test/prod schema drift. Realm names need not equal canonical ids (unit test uses harbor-members realm ->harborcu).
- Named fixed JWT validators per realm with bank-realms forwarding scheme. Parsed unvalidated iss selects only an allowlisted validator; signature/issuer/audience/lifetime still validated. Resolve canonical tenant from validated exact issuer, check tenant_id/sub/name, remove inbound internal claim, synthesize core_banking_tenant for Wolverine. Route mismatch denied before endpoint session. Existing routes preserved; scoped OpenTenantAccount/GetTenantAccount get own feature files/contracts; Ping dynamic; Finance diagnostic registry-scoped.
- HIGH-confidence architectural learning from actual failing broker tests: unknown native tenant reaches durable-inbox DB lookup BEFORE handler error policy, can stall listener; simply throwing in custom mapper did not persist poison on pinned runtime. Fix uses documented listener UseInterop(runtime,endpoint) factory to decorate native RabbitMqEnvelopeMapper, validate contract/envelope/audit/registry before persistence, and reroute ONLY invalid traffic to internal RejectedBankEnvelope in master infrastructure inbox. Preserve native id/raw body, rejected tenant/type/reason; rejection-only session-free handler immediately MoveToErrorQueue. This is infrastructure quarantine, never fallback business tenancy. Valid message metadata/durable tenant paths preserved. Keep strict broker poison/no-write tests.
- Initial45 suites passed twice, broker negatives then exposed genuine gap (4/47failed including listener stall). Two mapper-throw tests still failed; normal master quarantine made unchanged targeted2 pass. Final47 suites passed twice, then shared-config live schema reapply test added.
- FINAL build0warnings/errors; two final cold Aspire suites48/48 passed each (~23s,22s), failures/skips0. Tests verify both issuers, two-way account+journal DB isolation, signed bad tenant claims, cross-bank scoped routes, registry failures, all4 schema initialization, actual Rabbit poison/no cross-bank writes, and twice reapplying production schema to same seeded databases without changing full event/stream/schema snapshots. Tester wrote tests only and never ran overlapping AppHost.
- README documents second-bank identities/provisioning/issuer flow/quarantine; E1 and E11-S1 resolver/readiness tasks ticked. Full evidence appended docs/validation/e0-backend-slice.md; decision inbox/backend-e1-tenancy.md. All validation containers/processes gone, reference scratch removed, no commit. Browser callbacks/full token negative matrix/standalone tracked replay and production publisher ACL/delegation remain future scope.


### 2026-10-19 — E7-S2 durable transactions, retries and idempotency
- Added optional tenant-scoped `Idempotency-Key` to both open-account POST routes. It hashes the key and canonical body, stores only digests plus original account ID in the same Marten transaction/outbox, deterministically derives keyed account IDs from tenant+key to prevent concurrent duplicate streams, returns original 201/Location/body for same-body replay, 409 for body conflicts, 400 for malformed keys.
- Explicit durable inbox on each business listener and durable outbox on Accounts publisher; native DLX disabled at transport and listener. Bounded three-delay policies cover `NpgsqlException`, `TimeoutException`, and pinned Marten `ConcurrentUpdateException`, then use Wolverine PostgreSQL dead-letter storage. Dead letters replay by setting exact envelope ID `replayable=true`; E1 ingress quarantine unchanged.
- `AccountOpened.AccountId` is stable Finance dedupe identity and is emitted/persisted as `source_event_id`; actor, validated subject, issuer, tenant, publisher and username relay propagate, without bearer tokens or roles. CritterWatch's `AllowDurableEndpoints` acknowledges explicit durable service queue configuration; blanket policies are not used.
- Evidence: `docs/validation/e7-durability.md`; decision inbox `backend-e7-durability.md`. Full solution build 0 warnings/errors. Two consecutive cold Podman Aspire runs each 55/55 passed (0 failed/skipped); `podman ps -a` empty afterward. No commit.


### 2026-10-20 — E11-S2/S3 role and service authorization complete
- Moved fixed multi-realm JWT registration and authorization policy mapping into ServiceDefaults; named policies enforce exact issuer, audience, zero clock skew, canonical tenant and role. `RequireAuthorizeOnAll` applies to all Wolverine endpoints; the existing Finance diagnostic remains Development-only and is ops-only. Customer account GET checks validated `party_id` against the stored account owner; optional teller `partyId` is stored in the Accounts domain event and included in idempotency digest, while shared integration contract V1 wire shape remains unchanged.
- Added plain-data `AuditActor`/`AuditContext` abstractions; Accounts events retain allowlisted human context, Finance events record native `accounts-service` actor separately, and EOD events store `finance-jobs` service subject/issuer plus distinct initiating ops username/subject/issuer with correlation/causation. No bearer tokens or roles are forwarded/stored.
- Rabbit sender mappers set native AMQP `UserId` from provisioned service configuration, and Finance checks the actual incoming property before tenant inbox persistence. Contract/envelope/header tenant and issuer, source, publisher and operation are independently checked; rejected messages have credentials stripped and use the existing master-store quarantine seam.
- Added ops-only Finance EOD trigger/status. The API acquires and validates the bank-specific `finance-jobs` client-credentials JWT (exact issuer, API audience, exp with zero skew, tenant, `azp`, role), then publishes a durable message without token forwarding. Finance handler validates trusted broker service, canonical tenant and operation before Marten writes; EOD event is tenant-scoped and queryable by job id.
- README access matrix, `docs/validation/e11-identity.md`, E11-S2/S3 checklist and `decisions/inbox/backend-e11-authz.md` updated.
- Validation: full build 0 warnings/errors; contract tests 5/5; two consecutive cold Podman Aspire full suites 102/102 each, failures/skips 0 (54s,55s). After each run Podman `ps -a` empty; ports 18080/18084 free. No commit.


📌 Team update (2026-10-20T11:20:00-04:00): Per-BC message contracts now live in CoreBanking.Party.Contracts, CoreBanking.Products.Contracts, CoreBanking.Accounts.Contracts, CoreBanking.Accruals.Contracts, and CoreBanking.Finance.Contracts; the message-free shared kernel is CoreBanking.Contracts.Abstractions. Events are owned by publishers, commands by consumers; wire aliases are preserved. — decided by Brad Jolicoeur, implemented by Architect.