# E9-S1 — Domain tests and isolated Accounts HTTP authorization

## Scope and existing coverage

These bounded slices add fast domain tests in the existing `CoreBanking.Tests`
project, not a new test project or a new infrastructure fixture.
`FinanceInvariantTests` already checks balanced versus unbalanced journals and
Finance envelope provenance. `FinanceJournalRecoveryTests` and
`GeneralLedgerTests` exercise persistence/projections and posting flows through
Aspire. Existing identity and account HTTP tests also use Aspire/HTTP clients;
they are not Alba scenarios.

`GLJournalInvariantTests` adds 18 deterministic cases against the production
`GLJournalTransaction.Apply` and `ValidateForPosting` entry points:

- USD, CAD and EUR journals with three balanced lines preserve amounts and all
  source/audit metadata, including distinct business, source and posting times.
- Missing account identity or posting timestamp, unsupported/lowercase/missing
  currency, null/empty/single-line collections, null lines, missing/empty/blank
  ledger account names, balanced sub-cent amounts, and unbalanced lines are
  rejected for both posting and replay.
- Each invalid case leaves a previously applied aggregate unchanged, including
  its identity, lines, currency and temporal/source metadata.
- A new posting requires a nonempty source event ID, while legacy aggregate
  replay intentionally falls back to the account ID.

`ProductTermsInvariantTests` directly exercises the production
`ProductTerms.IsValid` rule for fee constraints not covered by the existing
HTTP product tests: exactly 100 rules and a 64-character code are accepted;
101 rules, a 65-character code, a sub-cent amount, and a null rule collection
are rejected.

The selected classes are outside `AspireCollection`; these checks require no
external services, credentials or fixed waits and do not start an AppHost,
container, browser, Keycloak, broker or database. No user-owned resources were
stopped or modified.

## Validation — 2026-10-28

Build and focused test run (exit 0):

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~GLJournalInvariantTests|FullyQualifiedName~FinanceInvariantTests' --verbosity minimal
```

Focused repeat after build:

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~GLJournalInvariantTests|FullyQualifiedName~FinanceInvariantTests' --verbosity quiet
```

Result: **28 passed, 0 failed, 0 skipped**, comprising 18 new journal cases and
10 existing Finance invariant cases. The build emitted the repository's NU1507
multiple-package-source warnings. `git diff --check` passed.

## Product terms validation — 2026-10-29

Focused run (exit 0):

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~ProductTermsInvariantTests' --verbosity minimal
```

Result: **5 passed, 0 failed, 0 skipped**. This covers the inclusive fee-rule
count/code-length boundaries and rejection of over-limit, sub-cent, and null
fee-rule inputs. The build emitted 16 existing NU1507 package-source warnings
and no errors. `git diff --check` passed.

## Not proved

The domain-only runs above do not validate HTTP routing, Alba hosting or
authorization; the bounded HTTP validation below covers only anonymous denial.
Neither these isolated domain slices nor the bounded Alba test validates JWTs;
Alba covers anonymous denial only. Existing Aspire
`IdentityTokenTests` and `AccessPolicyTests` separately cover both-bank JWT
validation and endpoint authorization. The E11 validation record documents
their live evidence: two consecutive cold full-suite runs passed **102/102**,
including both realms' negative-token cases and the access matrix. The Aspire
tests use Keycloak-issued tokens for wrong-audience, expiry and tenant-claim
cases, plus a locally generated ephemeral RSA key for the unknown issuer; they
are infrastructure-backed integration tests, not deterministic offline JWT
fixtures. This supports only the E9-S1 JWT/endpoint sub-checkbox. The adjacent
E9-S1 browser-facing login/token-validation integration-test checkbox remains
open; the E11 record documents a manual browser flow, not an automated
regression test. Marten timestamp replay and projection lag/rebuild behavior
also remain open. Merely preserving business/source/posting metadata in memory
does not prove a temporal query or projection. Other domains' core rules and
the broad E9-S1 checklist remain open. E9-S2 and the E8 restart-recovery blocker
are unchanged.

## Alba HTTP validation — 2026-10-29

`AccountAuthorizationHttpTests` adds three infrastructure-free cases using
Alba **8.5.3** with the existing Wolverine.HTTP **6.51.1** packages:

- Anonymous GETs on `/api/accounts/{id}` and
  `/api/tenants/demobank/accounts/{id}` return **401** and exactly one
  `WWW-Authenticate: Bearer` header. Each response must have the expected
  matched `RouteEndpoint` and production `AccountRead` authorization metadata.
- An unknown URL returns **404** without a `WWW-Authenticate` header, guarding against
  a blanket authorization/fallback response masquerading as endpoint coverage.

### Bootstrapping seam and safety boundary

Accounts `Program` eagerly requires all tenant database and broker configuration.
`AddAccountsPersistence` also registers startup schema application, resource
setup, the async daemon and Wolverine persistence. `Program` adds RabbitMQ
provisioning/listeners and realm readiness. None is needed to test an anonymous
request rejected before endpoint execution, and none is run here.

Instead, `AlbaHost.For(WebApplicationBuilder, configureRoutes)` starts an
in-memory TestServer using only the two **actual production endpoint types**
discovered from their production assembly. No endpoint method/route clone or
authentication stub is introduced. The host calls production
`AddBankAuthentication` against a synthetic HTTPS `.invalid` issuer, then uses
the same authorization middleware, `RequireAuthorizeOnAll` and canonical tenant
claim convention as Accounts. Wolverine runs in `MediatorOnly` mode with
message-handler discovery disabled and HTTP discovery restricted to those two
read endpoints.

`IQuerySession` is registered with a throwing factory: any accidental persistence
resolution fails the request. The JWT backchannel likewise throws rather than
making discovery/signing-key HTTP calls. Configuration sources are cleared, and
the host never registers database connections, broker transports, resource setup
or realm-readiness hosted services. The class uses its own shared xUnit fixture,
not `AspireCollection`. No AppHost, fixed port, external service, fixed wait,
schema operation or browser interaction is involved. Production code is unchanged.

### Exact validation

After adding the package references, the first targeted `dotnet test` restored
Alba successfully but found a missing HTTP extension-method import; it was
corrected before the successful runs.

```sh
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-restore --filter 'FullyQualifiedName~AccountAuthorizationHttpTests' --verbosity quiet
dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~AccountAuthorizationHttpTests' --verbosity quiet
git diff --check
```

Result: **3 passed, 0 failed, 0 skipped**. The build emits the existing **16 NU1507**
multiple-package-source warnings (`nuget.org`, `jasperfx`), with no compile errors
or other package warnings. The no-build repeat passes. `git diff --check` passes.

This proves isolated Alba hosting, Wolverine endpoint discovery and anonymous
authorization challenges, **not** the production `Program` registration/startup,
authenticated responses, tenant-claim/path mismatch decisions, JWT validation,
browser login, realm discovery, persistence, timestamp replay, projection
lag/rebuild or restart recovery. The parent Alba checklist item remains open
for broader HTTP coverage; E9-S2 is unchanged.
