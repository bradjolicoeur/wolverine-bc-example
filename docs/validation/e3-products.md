# E3 — Product catalog and account terms

## Platform requests

Add `products-service` on HTTP port 18086, `products-demobank` / `products-harborcu` databases, and RabbitMQ `products` publisher identity (mapped to `products-service`). Use existing `ops` realm role for product management; no new realm role is required. Accounts subscribes on `accounts.product-catalog`. Products uses its service-specific durable control queue; broker-injected local commands are quarantined. No hidden demo product seeding.

## Backend API surface

All product routes are `/api/tenants/{tenantId}/products`. Issuer-derived tenant must match route. Writes require `ops`; reads allow `ops`, `teller`, `customer-service`, `auditor`.

- POST `/products`: `{ "name": "Synthetic Savings", "productType": "Savings", "friendlyCode": "DEMO-SAVE" }` → 201 `{ productId }` (optional tenant-local `Idempotency-Key`).
- POST `/products/{productId}/versions`: `{ effectiveFrom, currency, annualInterestRate, feeRules: [{ code, amount }], dayCountConvention, roundingPolicy }` → 201 `{ productId, productVersion }`. Defines an immutable candidate version. Dates must strictly increase; currency USD/CAD/EUR, annual rate 0..1 inclusive, nonnegative fees with unique nonempty codes, day count Actual365/Actual360, rounding ToEven/AwayFromZero. All terms required.
- POST `/products/{productId}/versions/{productVersion}/publish`: → 200; publishing is idempotent. Published candidates cannot be modified; changes require a new version with a strictly later effective date.
- POST `/products/{productId}/retire`: → 200; retirement is immediate and terminal.
- GET `/products?asOf=2026-10-20`: → 200 catalog of latest published effective version per nonretired product. `asOf` is required ISO calendar date: explicit bank business date, independent of server timezone/DST, no implicit UTC/local-date inference. Historical queries exclude products retired now (not a historical retirement ledger API).
- GET `/products/{productId}`: → 200 product/version details, including draft/published status (staff only).

Malformed input → 400; unknown aggregate/version → 404; invalid state/order → 409; unauthenticated → 401; forbidden/cross-tenant → 403. Version updates are append-only, no PUT/PATCH. Features live under `Features/` (established service convention, superseding plan's `Endpoints/`).

Contracts: evolve publisher-owned `ProductVersionPublishedV1` additively with fee rules/rounding and retain existing message identity. Add `ProductRetiredV1`. Products commits events/version documents and durable outbox atomically. Its catalog is an async Marten aggregate snapshot projection (`DaemonMode.Solo` for this single-instance demo), so reads may briefly lag writes; callers poll after publishing/retiring. Accounts validates native RabbitMQ publisher identity + tenant/issuer/audit context before tenant inbox. Accounts maintains a per-tenant available-version model, eventually consistent with Products.

Account opening (both existing routes) adds required `productId`, optional `productVersion`, and required `asOf` calendar business date. Select latest published effective version at that date (an explicit version must equal the eligible latest version). Retired/unavailable/future product → 400 before writes. Eligible Party remains required. Account event/aggregate stores complete immutable terms snapshot; future publications cannot change existing accounts. No cross-service synchronous lookup.

## Validation evidence

Completed E3-S1 and E3-S2. Products uses endpoint/handler-per-file `Features/` slices and composition-only `Program.cs`; no hidden production/demo seeding.

- Final `dotnet build CoreBanking.slnx --nologo -v:q`: **0 warnings, 0 errors**.
- `dotnet test tests/CoreBanking.Contracts.Tests`: **56/56 passed**, failed/skipped **0**. Coverage includes unchanged existing ProductVersionPublishedV1 identity/constructor, legacy payload defaults, full fee/rounding round trip and the publisher-ownership ledger including ProductRetiredV1.
- Two consecutive **cold** full-suite runs with `PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests`: **155/155 passed each**, failed/skipped **0**, durations **6m17s / 6m18s**. Each run began with no containers; no source/test edits between these runs.
- Tests prove version immutability, strictly increasing dates, draft/future/retired filtering, exact effective-date/calendar boundaries, explicit ISO business dates independent of timezone inference, currency/rate/fee/day-count/rounding validation, role and tenant isolation, account snapshot stability after new versions, unavailable/foreign/retired/stale version rejection without writes, and broker provenance/local-command injection quarantine.
- The first exploratory cold run was **154/155**: one strict no-write snapshot raced its own preceding draft's async catalog projection. Tester fixed setup to wait for the exact draft/define/publish/retire projection state **before** capturing baselines. No assertion was weakened; the two fresh cold passes above followed that fix.
- Final `podman ps -a` had **no running or stopped containers**. Listeners on 18080/18081/18082/18083/18085/18086 and 15888, and CoreBanking/DCP processes were absent. Backend's runtime-busy marker was removed after validation. No processes not owned by this task were stopped; no commit created.

### Implementation notes

Published-version terms are append-only (there is no version update route); each later definition uses a strictly later effective date. Local event/version-document/outbox writes are one transaction, with optimistic aggregate concurrency. The catalog is asynchronously projected from those events. Accounts' `AvailableProduct` is a tenant-local document with optimistic concurrency, immutable version entries and a terminal retirement tombstone, so late/replayed publications cannot reactivate a retired product. Account snapshots retain product/version/effective date, currency, annual rate, fee rules, day-count and rounding; `businessDate` is retained separately. Opening-key digests include product/version/business-date selection. Idempotent replay returns the original response even if later retirement would prevent a new opening.

Business-date semantics intentionally require explicit `asOf` (no implicit server date or UTC-to-bank conversion). Clients choose the bank calendar date; this synthetic API does not establish or close an authoritative bank business clock. A future version may be selected only when it is effective at the **requested** business date. Historical catalog queries still exclude terminally retired products, so this is not a historical availability ledger. Currency conversion and production product/pricing policies are out of scope.


### Platform

Validated 2026-10-20 on macOS with .NET SDK 10.0.401 and Podman only
(`PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman`). Before starting,
TCP 18080/15888 had no listeners, `podman ps` was empty, and the Backend runtime-busy
marker was absent.

- AppHost and the complete solution build succeeded with **0 warnings, 0 errors**.
  Products was added as an AppHost project reference after its standalone build
  succeeded. Its Development launch profile is present.
- Accounts (18081), Finance (18082), CritterWatch (18083), Party (18085), and
  Products (18086) `/health` endpoints all returned **200**. Keycloak discovery
  returned **200** for both `demobank` and `harborcu`.
- Keycloak 26.6.4 startup logs reported both realm imports. Existing `ops1` and
  `ops2` users provide the required product-management role; no product-specific
  realm role or user was needed. AppHost startup validation checks the enabled
  `ops` fixture in each realm.
- PostgreSQL contained `products-demobank`, `products-harborcu`, and
  `products-master`. Both tenant databases had `mt_events` and Wolverine incoming /
  outgoing envelope tables; the master database had both envelope tables.
- RabbitMQ imported `products-service` with no management tags. `products`,
  `accounts.product-catalog`, and `critterwatch` each had **1 consumer**; the
  existing `accounts`, `accounts.party-eligibility`, `finance`,
  `finance.account-opened`, `finance.eod`, and `party` queues also each had one.
  Broker definitions use the shared fixture helper that salts and hashes service
  passwords; the Products secret is the Aspire secret parameter
  `rabbitmq-products-password` with disposable `products-rabbit-local-only` default.
- No product rows or demo products were seeded by AppHost. This smoke verified
  hosting/readiness, not the product publish-to-account workflow (covered by the
  Backend/Tester E3 tests).

Stopped the Platform-owned AppHost using `aspire stop --apphost src/CoreBanking.AppHost
--non-interactive`. Afterwards Podman had no running containers and listeners on
18080-18086 and 15888 were absent. The runtime-busy marker was removed and the
runtime-free marker published. No other process was stopped; no changes were
committed.


## Portal slice 3 — metadata and all-status catalog (2026-11-04)

New drafts require explicit `productType` (`Checking` or `Savings`) and `friendlyCode`
(2–20 uppercase letters, digits or hyphens). Name retains its 120-character limit.
Codes are unique within each bank, reserved atomically with drafting/assignment,
and never released on retirement. Exact keyed draft retries compare all three
semantic fields; pre-change receipts can still replay their original metadata-free
request. New events add metadata without changing stored `ProductDrafted` or
existing economic contracts. Legacy products remain null/unassigned.

Staff (`ops`, `teller`, `customer-service`, `auditor`) may read:

- `GET /api/tenants/{tenantId}/products/catalog?status=all&query=save&page=1&pageSize=20`.
  Status is `all`, `draft`, `published` or `retired`; query is optional, trimmed,
  2–120 characters and a literal case-insensitive name/code substring. Paging is
  1-based, defaults to 20 rows and permits 1–100. Unknown/duplicate parameters,
  invalid status/paging and overflow return 400; unmatched collections return 200.
  Sorting is uppercase name then product ID; count/filter/page execute in PostgreSQL.
  One item represents a product, including empty drafts, unpublished versions,
  future-effective published versions and retired products.
- Known-ID detail immediately folds the stream and adds nullable metadata.
  The existing published `?asOf=yyyy-MM-dd` array retains its selection semantics
  and adds nullable metadata. A catalog Published card is **not** account-selection
  evidence; continue selecting an effective version through the as-of endpoint.

Catalog rows use the existing async `DepositProduct` single-stream snapshot.
`freshness` compares `DepositProduct:All` progress with the highest relevant event
sequence in the same tenant database. Progress is observed before reading rows;
new concurrent commits can conservatively report stale, never borrow a later
watermark to certify an earlier read. Empty source is fresh at zero; missing
progress with nonzero source is stale. Progress timestamp/age is included when
available. Count/page are not a snapshot export guarantee.

### Explicit operator backfill and rollout

No name/rate inference or automatic classification occurs. Operations can assign
one legacy product via `POST .../products/{productId}/display-metadata` with
`{ "productType": "Checking", "friendlyCode": "DEMO-CHK" }`, or send an explicit
mapping to `POST .../products/display-metadata/backfill`:

```json
{ "items": [{ "productId": "00000000-0000-0000-0000-000000000001",
              "productType": "Checking", "friendlyCode": "DEMO-CHK" }] }
```

The GUID above illustrates an operator-selected **existing** product, not a seed.
The batch accepts 1–100 distinct products/codes; each item commits independently
and returns its own `ProductCommandResult` status/error. Re-run a partial batch
with identical mappings. A repeated assignment does not append or republish;
changed metadata/code returns 409. Missing reservation documents can be repaired
from the assigned product through the same command. Conflicting restore facts
must be reconciled before new drafting; never discard a reservation to reuse a code.
Backfill publication reads protected stream state, not a stale async snapshot.

Metadata publishing is controlled by `ProductMetadataPublication:Enabled` (default **false**); Aspire explicitly enables it after the Accounts consumer is available. The existing Products economic publication is unaffected. Outside AppHost, enable the gate only after deploying the consumer, then use Operations' `POST .../products/{productId}/display-metadata/publish` to replay metadata for all published historical versions (including retired ones). That replay returns 409 when the gate is disabled. It deliberately allows duplicate messages; the consumer treats identical revisions as no-ops, rejects conflicting same revisions and ignores older revisions.

The separate `ProductDisplayMetadataPublishedV1` message uses the existing
`products.events` exchange / `accounts.product-catalog` queue and durable outbox,
with native RabbitMQ user `products-service`, the same actor/issuer/tenant headers
and `source_event_id=productId/version` as the economic publication. Unassigned
legacy metadata has revision 0; assignment starts at revision 1. No broker permission
expansion is needed for this existing topology; its broad local-demo broker ACLs
are unchanged. Incoming broker attempts to invoke local metadata commands are
quarantined. Slice 4 adds the Accounts consumer, which validates the broker publisher
identity and tenant/provenance, then enforces duplicate and revision ordering before
maintaining its local display label. Aspire waits for Accounts before enabling the
publisher; existing versions still require the explicit Operations replay below.

Rebuild `DepositProduct` in each tenant after deploying the extended fold/indexed
search fields so pre-existing snapshots receive normalized names and metadata.
Rebuild folds old+new events; it never classifies legacy products or emits messages.
Reconcile known-ID details while async catch-up is pending. There are no BFF/UI
changes or production startup backfill in this slice.

### Slice validation

Solution build succeeded. New focused tests: **51/51**; existing isolated Products
and compatibility tests: **30/30**; contract suite: **67/67**; existing fast CI group:
**143/143**. Counts overlap and must not be summed as unique tests. Focused tests
own a standalone PostgreSQL container (Docker or Podman, random loopback port)
and production Products Alba host with external transports stubbed; no live Aspire,
Keycloak or RabbitMQ run was performed. Tests cover actual SQL/paging/wildcards,
paused/empty/caught-up progress, two-bank role/isolation checks, deterministic code,
keyed-draft/backfill/progress races, retired reservations/repair, projection rebuild,
legacy receipt replay, real transaction rollback before outbox publication, actor
relay/native publisher identity, and metadata duplicate/revision folding.


### Slice 4 rollout and replay

Aspire sets `ProductMetadataPublication:Enabled=true` for Products after the Accounts `accounts.product-catalog` listener and its `products-service` publisher-identity validation are deployed. Existing published product versions that were assigned metadata while publication was disabled are recovered with the Operations route `POST /api/tenants/{tenantId}/products/{productId}/display-metadata/publish` once per product and tenant. Each call republishes the current immutable display revision for every published version through the durable outbox; Accounts treats exact duplicates and older revisions as no-ops and rejects conflicting same-revision values. Legacy products without explicit display metadata remain Pending; replay does not infer a product type or code.
