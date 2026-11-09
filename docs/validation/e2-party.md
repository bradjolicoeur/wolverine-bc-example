# E2 Party onboarding integration surface

## Platform requests

- Add `party-api` resource with references to RabbitMQ and tenant databases `party-demobank` and `party-harborcu`, and CritterWatch, following Accounts.
- Rabbit service principal `party-service`: allow publishing Party integration events to Accounts' durable queue. Accounts must accept Party identity on these messages. Finance must not consume Party events.
- Add `customer-service` role (or retain `teller`, which is also accepted) for party registration and KYC. Auditor is read-only. Customer users cannot register/run KYC.
- Give customer1/customer2 `party_id` claims matching deterministic synthetic party ids: customer1 `11111111-1111-1111-1111-111111111111`, customer2 `22222222-2222-2222-2222-222222222222`. Tests register these explicit ids before opening accounts. No production seeding.

## Backend API surface

- `POST /api/tenants/{tenantId}/parties`: teller/customer-service; body `{ "partyId": "optional-guid", "syntheticName": "SYNTHETIC APPROVE customer1", "syntheticDocument": "DEMO-APPROVE-001" }`. Creates Party and case, runs deterministic KYC through durable local command. Returns 201 `{partyId,onboardingCaseId}`; 400 invalid fixture; 403 wrong bank/role; 409 duplicate party. Optional `Idempotency-Key` follows Accounts: 1–128 printable ASCII; same key/body returns original 201, changed body 409, invalid key 400.
- `POST /api/tenants/{tenantId}/parties/{partyId}/kyc`: teller/customer-service; rerun is idempotent; 202; 404 missing party.
- `GET /api/tenants/{tenantId}/parties/{partyId}/onboarding`: teller/customer-service/auditor; 200 projected status with `partyId,onboardingCaseId,state,reasonCode,lastUpdatedVersion,lastUpdatedPosition`; 404 missing/not-yet-projected; 403 cross-bank.
- Names and document references must be nonblank, at most 128 characters, and control-free; neither requires a demo prefix. References beginning `DEMO-APPROVE-` select simulated approval (`SYNTHETIC_APPROVED`); all other valid references select simulated rejection (`SYNTHETIC_REJECTED`). This is a local example, not real KYC.
- Party contracts: existing `PartyEligibleV1`, new `PartyIneligibleV1`. No names/documents/evidence in events. Per-tenant Accounts eligibility read model consumes these through authenticated broker envelopes.
- Both account-opening routes require body `partyId` (plus existing fields). Missing/ineligible/foreign-tenant party yields 400 and no account. Customer reads require `party_id` ownership, not subject id. Wait for eligibility propagation before opening an approved account.

## Optional synthetic profile extension

See [README profile schema and limits](../../README.md#party-owned-synthetic-profiles)
for the complete request contract and examples. The registration `profile` is
optional; existing fixture/KYC payloads and eligibility contracts are unchanged.
`GET`/`PUT /api/tenants/{tenantId}/parties/{partyId}/profile` manage a Party-owned
mutable document, never an event-sourced profile. Registration uses one
Marten/Wolverine transaction for streams, profile, idempotency and local KYC
outbox. Profile data stays on HTTP ingress and in that document, not a durable
Wolverine request message. Only a digest of a registration request is retained
for idempotency; errors do not echo invalid values.

Staff reads: teller/customer-service/auditor. Writes: teller/customer-service.
Customers read only their own validated `party_id`; ownership is checked by the
authorization policy before loading a document. Non-owner/foreign bank/ops
requests return 403; missing Party/profile returns 404 for authorized callers.
Authentication and ownership claims remain Keycloak-owned.

`PartyProfileTests` covers person/organization data and all six country/type tax
combinations, masked-only output, profile replacement, legacy registration,
idempotency with subsequent edits, invalid/null/bounded inputs with no partial
writes, staff role matrix, both tenant/ownership boundaries and anonymous denial.
It captures actual Rabbit payloads and queries both Party and onboarding streams,
requiring unchanged eligibility contracts and no profile fields/values in events.
It also verifies that updates leave stream rows and projected eligibility unchanged.

Run this and the directly coupled existing regressions **without another
AppHost/test run**:

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore \
  --nologo -v quiet -p:NoWarn=NU1507 \
  --filter 'FullyQualifiedName~PartyProfileTests|FullyQualifiedName~PartyOnboardingTests|FullyQualifiedName~AuditPropagationTests|FullyQualifiedName~PartyBrokerProvenanceTests'
```

Verified 2026-10-27: **64 passed, 0 failed, 0 skipped** (39 profile cases plus
25 existing onboarding/audit/broker regressions; 1 minute 16 seconds). This final
cold run includes legacy idempotency digest compatibility, null/missing profile
rejection and independent profiles sharing the same Party ID in both banks.
Build succeeded; the existing AppHost ASPIRE010 bundle warning remains.
Podman container listing and fixed-port/process checks were empty after teardown.

Scope exclusions: no real tax IDs, verification/vendor checks, identity login
management, beneficial ownership, profile audit history or profile-derived
eligibility. PUT replaces the complete profile (last-write-wins); masking is not
encryption. Existing `OnboardingStarted` retains its original synthetic KYC
fixtures, but never any optional structured profile data.

## Pinned API verification

- Compiled against Wolverine **6.51.1**, Marten **9.50.3** without adding/upgrading packages.
- `RunSyntheticKycHandler` uses `[WriteAggregate] OnboardingCase` and returns `Wolverine.Marten.Events`; Wolverine loads/locks the case and appends returned events within the same Marten/outbox transaction as the Party decision.
- `OnboardingStatusProjection` derives from `SingleStreamProjection<OnboardingStatus, Guid>`, applies `IEvent<T>` metadata (`Version`, `Sequence`), and is registered with `ProjectionLifecycle.Async`. `AddAsyncDaemon(DaemonMode.Solo)` runs the local demo daemon over both statically mapped tenant databases. Marten explicitly states its async daemon works with multiple databases without additional enablement. Solo is for this single-instance example, not a production HA topology.
- References: [Wolverine aggregate handlers](https://wolverinefx.net/llms-full.txt), [Marten multitenancy/daemon guide](https://martendb.io/llms-full.txt). Build proves the pinned signatures; cold full-stack projection tests below are the behavioral gate.

## Platform

Validated 2026-10-20 on macOS with .NET SDK 10.0.401 and Podman only.

### Hosting and fixtures

- `party-api` listens on `http://localhost:18085`, leaving browser-login port 18084 untouched.
- Aspire provisions `party-master`, `party-demobank`, and `party-harborcu`; Party waits for all three, RabbitMQ, Keycloak, and CritterWatch. All API resources receive the explicit two-bank registry, including Party connection names.
- `rabbitmq-party-password` is an Aspire secret parameter with a disposable local-only default. Existing broker fixture generation salts/hashes the new `party-service` credential; it has no administrator/impersonation tags. Permissions intentionally retain the existing shared-vhost demo pattern, not per-bank ACL isolation.
- Both realm exports retain existing teller/customer-service onboarding roles. Customer ownership claims exactly match the requested deterministic GUIDs above; AppHost validates them before starting resources. No production data or automatic Party seeding was added.
- Party project reference was added only after Backend's standalone build passed. Party and shared DemoFixtures projects are included in `CoreBanking.slnx`.

### Build and focused validation

```sh
dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --nologo -v minimal
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj \
  --filter 'FullyQualifiedName~BankTenantRegistryTests|FullyQualifiedName~RealmFixture' \
  --nologo -v minimal
```

AppHost and final `dotnet build CoreBanking.slnx --nologo -v minimal`: **0 warnings, 0 errors**. Focused tenant/realm tests: **5 passed**.
A first concurrent test compilation saw unfinished `PartyProbe.cs`; Tester fixed it before the successful rerun.

### Live Podman evidence

```sh
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project src/CoreBanking.AppHost --no-build
```

Before launch, `lsof -nP -iTCP:18080 -sTCP:LISTEN` showed no listener,
`podman ps` was empty, and no Backend runtime-busy marker existed. Platform
published a runtime-busy marker for the entire smoke window.

The first runtime exposed Party's missing Development launch profile: HTTP
metadata validation caused `/health` to fail. Backend added the same explicit
Development HTTP profile used by Accounts/Finance. After stopping the owned
AppHost, rebuilding, and starting cleanly:

- `/health` on Accounts 18081, Finance 18082, CritterWatch 18083, and Party 18085 all returned **200**; Party body was `Healthy`.
- Keycloak **26.6.4** logs explicitly reported both `Realm 'demobank' imported` and `Realm 'harborcu' imported`.
- PostgreSQL listed `party-demobank`, `party-harborcu`, and `party-master`. Each tenant database contained `mt_events`, `wolverine_incoming_envelopes`, and `wolverine_outgoing_envelopes`; the master contained both envelope tables.
- RabbitMQ reported `party-service` with empty management tags; `party`, `accounts.party-eligibility`, and `critterwatch` each had **1 consumer**.
- An authenticated Demo Bank teller registered a fresh synthetic GUID party: **201**. Polling onboarding reached **Eligible**, reason **SYNTHETIC_APPROVED**, `lastUpdatedVersion=2`, `lastUpdatedPosition=4`. Tokens and credentials remained only in memory and were not recorded.
- Party-to-Accounts account-opening behavior is covered by Tester's subsequent integration suite; this Platform smoke does not claim to validate that end-to-end path.

Stopped the owned AppHost with `aspire stop --apphost src/CoreBanking.AppHost
--non-interactive`. Afterwards `podman ps` was empty and ports **18080/18085**
had no listeners. Removed the local runtime log and busy marker; published
`platform-e2-runtime-free.md`. No external processes were terminated and no changes
were committed.

## Validation notes

- Platform cold live smoke: all service health checks 200; both realms imported; all Party schemas and broker consumers ready; registration 201 progressed to Eligible/SYNTHETIC_APPROVED with version 2 and sequence 4.
- Initial targeted onboarding run: 9 passed / 5 failed, all five caused by the test probe reading camelCase `isEligible` from Marten's PascalCase document JSON. Direct database inspection confirmed correct approval/rejection rows and no eligibility quarantine. Tester corrected probe casing without weakening outcome assertions. Full cold reruns are the acceptance gate below.
- Direct event inspection confirmed Party and case registration/decision events retain teller username, actor subject, realm issuer, canonical tenant, correlation and causation, without bearer credentials.
- Party's Rabbit control queue rejects local `RegisterParty` / `RunSyntheticKyc` messages before tenant persistence. These commands can only enter through authorized HTTP or the durable local KYC queue; they are not public integration messages.

## Final acceptance evidence (2026-10-20)

- Full solution build: **0 warnings, 0 errors**.
- Contract suite: **53 passed, 0 failed, 0 skipped**, including new publisher ownership/wire identity/additive compatibility/privacy coverage for PartyIneligibleV1.
- Broker provenance focus: **10 passed**, covering nine invalid eligibility contexts/control-queue bypasses plus local RegisterParty broker injection.
- Final cold full run 1: **127 passed, 0 failed, 0 skipped** (~1m57s).
- Final cold full run 2: **127 passed, 0 failed, 0 skipped** (~1m56s).
- Each final run started with `podman ps -a` empty and no Keycloak port listener. Final `podman ps -a`, ports 18080/18085 and CoreBanking/DCP process checks were empty. Only test-owned runtimes were started; no existing process was killed.
- Test harness intentionally reuses `CoreBanking.Tests` and its one Aspire HTTP fixture, not an additional `CoreBanking.Party.Tests`/Alba runtime. Status freshness, both-bank isolation, all role combinations, auditor read-only, customer claim alignment, approved/rejected/foreign/missing-party account gating, idempotency and broker provenance are real full-stack assertions.
- Initial full-suite failures identified five old raw account setup calls missing approved parties plus one test JSON payload-shape assumption. Tester updated setup to onboard eligible parties and corrected Marten JSON casing/root access; no outcome assertions were weakened. The two final passing runs include all corrections and the additional broker-ingress test.

Commands:

```sh
dotnet build CoreBanking.slnx --nologo -v:q
dotnet test tests/CoreBanking.Contracts.Tests --no-build --nologo -v:minimal
PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests --no-build --nologo -v:minimal
# Repeat the full suite only after the first runtime has disposed and podman ps -a is empty.
```
