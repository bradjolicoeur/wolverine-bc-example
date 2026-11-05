# Portal read BFF — spec 07 slice 6

The portal maps the spec 07 read APIs without acquiring a database connection or
service identity. Tenant paths are built from the validated signed-in session.
Query parsers reject unrecognized/duplicate keys, malformed values and encoded
delimiter attempts, then re-encode canonical values for the fixed downstream
path. The forwarding allowlist binds each method/path/query schema to its named
HTTP client.

| Browser route | Downstream client and route | BFF roles |
|---|---|---|
| `GET /bff/parties` | Party `GET /api/tenants/{sessionTenant}/parties` | teller, customer-service, ops, auditor |
| `GET /bff/parties/{partyId}/summary` | Party minimal summary | teller, customer-service, ops, auditor |
| `GET /bff/parties/{partyId}/accounts` | Party summary, then Accounts directory | teller, customer-service, ops, auditor |
| `GET /bff/products/catalog` | Products all-status catalog | teller, customer-service, ops, auditor |
| `GET /bff/finance/accounts/{accountId}/statements` | Finance statement collection | ops, auditor |
| `GET /bff/finance/accounts/{accountId}/statements/{statementId}` | Finance statement artifact | ops, auditor |
| `GET /bff/finance/periods/{periodId}` | Finance closed period | ops, auditor |
| `GET /bff/finance/periods/{periodId}/readiness` | Finance period readiness | ops, auditor |
| `GET /bff/finance/trial-balance` | Finance trial balance | ops, auditor |
| `GET /bff/accruals/accounts/{accountId}/input-status` | Accruals dated input evidence | ops |

Party-account composition makes one minimal Party-summary request before the
paged Accounts request. Both use the same validated tenant and bearer token.
The response retains both services' independent freshness and nullable product
labels. If Party summary is absent, invalid or unavailable, the BFF returns that
upstream failure and does not issue the Accounts request; it never substitutes
a cached name or an empty account page. All `/bff` responses are `no-store`.
Unmatched `/bff` paths, including malformed typed IDs, return 404 rather than
the SPA fallback.

The fixed `accruals-api` client uses service discovery at
`http://accruals-service`, disables redirects, and has the existing 15-second
bounded timeout. Aspire now references and waits for Accruals before starting
the portal.

Automated coverage exercises mapped BFF forwarding/composition, both-bank
tenant derivation, exact target-client/path/query mapping, role denials, query
attacks, expired-token behavior, freshness/null preservation, no-store, and
missing/failed Party summaries. The owning services retain their independent
authorization policies and tenant checks.

## Validation

- `dotnet test tests/CoreBanking.Portal.Tests --no-restore --verbosity quiet` —
  **48 passed, 0 failed, 0 skipped**.
- `dotnet test tests/CoreBanking.Tests/CoreBanking.Tests.csproj --no-build --no-restore --verbosity quiet --filter 'FullyQualifiedName~ContractScaffoldingTests'` —
  **14 passed, 0 failed, 0 skipped**, including downstream role-policy contracts.
- `dotnet build src/CoreBanking.AppHost/CoreBanking.AppHost.csproj --no-restore --verbosity quiet` —
  **passed**, including the fixed Accruals reference.
- `git diff --check` — **passed**.

Builds emit `NU1507` package-source mapping warnings for the configured
`nuget.org` and `jasperfx` sources; these are warnings, not failures. No known
baseline failures were exercised. Live Aspire/container validation was not run.
