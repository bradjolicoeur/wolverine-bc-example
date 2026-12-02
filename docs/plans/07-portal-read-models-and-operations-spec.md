# Portal read models and operations — implementation specification

**Author:** Architect · **Date:** 2026-11-04 · **Status:** Implementation design; §11 decisions accepted by Brad on 2026-11-04. No production implementation in this change.

## 1. Decision and scope

Build and verify the lookup/read contracts **before** replacing the real portal UI. Brad's round-2 direction supersedes the earlier existing-APIs-only restriction in [spec 06](06-core-banking-demo-portal-spec.md), not its staff-only, BFF, identity, privacy or service-boundary constraints. Default to a ready-made published product; product preparation remains an Operations detour. Allow zero opening funding and suggest $500. Opening funding is one `openingAmount` operation, not a second deposit.

Provide Party name search, Accounts by Party, Finance statement periods, and Products' all-status catalog. Add real product metadata and stable short account references. Expose existing servicing/process commands through explicit BFF routes. Support both a historical statement fixture and a separate real month-end journey. Neither account opening nor EOD acceptance implies statement issuance.

### Verified baseline and architectural constraints

All paths below are repository-relative. These are **observed code**, not future capabilities:

| Evidence | What it establishes |
|---|---|
| `src/CoreBanking.ServiceDefaults/BankTenantRegistry.cs`, `BankAuthentication.cs` | Fixed trusted issuers, canonical signed tenant, route/claim checks, role policies. `demobank` and `harborcu` are the provisioned tenants. |
| Each context's `Persistence/MartenConfiguration.cs` | Separate context databases **per tenant**, separate Wolverine master persistence, Solo async daemons; no shared business store. Party onboarding status, Accounts balances, Products snapshots and Finance statements are currently async. |
| `src/CoreBanking.Party.Service/Features/Onboarding/{Party,OnboardingCase,RegisterPartyHandler,RunSyntheticKycHandler}.cs`, `Features/Profiles/{PartyProfile,UpdatePartyProfileEndpoint}.cs` | Party streams contain eligibility and case identity, not display names. Legacy synthetic names/documents are in the onboarding case. Mutable profile data is deliberately not copied into events/messages. KYC appends `PartyScreened` and publishes eligibility. |
| `src/CoreBanking.Accounts.Service/Features/{ProductCatalog/AvailableProduct,PartyEligibility/EligibleParty,Accounts/DepositAccount,Accounts/OpenAccountEndpoint}.cs`, `Persistence/AccountBalanceProjection.cs` | Local eligibility/product replicas contain no names/types; account opening stores Party ID and immutable product terms. No issued display reference or accounts-by-Party endpoint exists. Balance documents contain unbounded activity lists and should not become directory payloads. |
| `src/CoreBanking.Products.Service/Features/Products/{DepositProduct,GetProductsEndpoint}.cs`, `Persistence/MartenConfiguration.cs` | Product has name, versions and retired state, but no Checking/Savings type or friendly code. Existing collection requires `asOf` and returns only effective published versions; the snapshot is async. Known-ID detail aggregates the stream. |
| `src/CoreBanking.Products.Contracts/V1/ProductVersionPublishedV1.cs`, `src/CoreBanking.Accounts.Service/Features/ProductCatalog/ProductVersionPublishedHandler.cs` | Published terms integration contract omits labels. Accounts rejects conflicting repeated terms; do not smuggle label corrections in as changed economic terms. |
| `src/CoreBanking.Finance.Service/Persistence/StatementProjection.cs`, `Features/Statements/GetStatementEndpoint.cs` | Async **single-stream** statement document keyed by statement ID; account, dates, current revision and positions already exist. Artifact reads currently require `auditor`. |
| `src/CoreBanking.Portal/{Program,PortalHttp}.cs`, `Security/{PortalAuthentication,DistributedCacheTicketStore}.cs` | Fixed downstream clients, explicit method/path allowlist, forwarded user's token, server-held tickets and one portal cookie. No Accruals client, withdrawal or process BFF routes today. `ForwardAsync` does not forward upstream `Location` headers. |
| `realms/{demobank,harborcu}-realm.json` | Human realm roles: `teller`, `customer-service`, `ops`, `auditor`, `customer`. `accounts-service` and `finance-jobs` are service roles. **There is no human `finance` role.** |
| `docs/mockups/portal-ux/README.md` | Designer's gap table is a proposal, not proof that its fixture labels or future statement periods exist in the services. |

**Ownership:** publisher owns integration events; consumer owns commands. New contracts belong in the relevant context contracts assembly, never the message-free shared abstractions. BFF gets no database connection and never acquires an elevated service token. A projection may query only its own context's tenant database. Cross-context data arrives by validated integration messages or authorized HTTP reads; there are no cross-context SQL joins or projection-time HTTP calls.

## 2. Common read contract

- Downstream tenant-path routes use `{tenantId}` matching the validated canonical tenant. Finance's existing tenantless routes use the signed tenant only. Explicit tenant sessions are required for new manual session creation; never use the default/master database for directory queries.
- Browser routes omit tenant selection. BFF derives tenant, builds downstream paths/bodies, and rejects attempts to override it. IDs are resource selectors, not authorization.
- New paged lists return `{ items, page, pageSize, totalItems, hasNextPage, freshness }`. `page` defaults to 1; `pageSize` defaults to 20, range 1–100. Invalid filters/paging return 400, valid unmatched collections 200 with `items: []`. No unrestricted export endpoint. Stable sorting ends with an identity tie-breaker. Offset paging is sufficient for the small demo; concurrent changes can move pages and are not a snapshot export guarantee.
- Lists return DTOs, not aggregates, complete profiles, full transactions or statement revision bodies. JSON names are camelCase; dates are `yyyy-MM-dd`; periods carry explicit inclusive start/end dates. Do not equate server time with bank business date.
- All BFF reads are `Cache-Control: no-store`; no shared browser cache, token logging, name-search query logging or PII-bearing telemetry. Bound/escape queries and use parameterized database queries.
- `freshness` is **local evidence**, not an assertion that RabbitMQ or every bounded context is caught up. Async shape: `{ kind: "async", projectionPosition, targetPosition, isFresh, checkedAt }`, where both positions are from the same named projection and **same tenant event store**. Target is the highest locally committed event relevant to that projection. Missing progress with a nonzero target is stale; a proven empty source is fresh at zero. Add progress timestamp/age when available. Do not compare account stream versions to global event sequence positions, or positions between services.
- Synchronous document reads use `{ kind: "transactional", checkedAt }` plus item revisions. This means committed local state was read, not that async screening or other contexts have completed. Read-after-write behavior and expected temporary absence must be explicit below.

## 3. Party-owned staff directory

### API

`GET /api/tenants/{tenantId}/parties?query=jam&eligibility=eligible&page=1&pageSize=20`

- `query`: required trimmed name fragment, 2–120 characters; literal case-insensitive substring against normalized display/legal/synthetic names. Whitespace normalization is deterministic. No regex/wildcard language; same normalization in search/index and tests.
- `eligibility`: `eligible | pending | ineligible | all`; default `eligible` for account opening. This filters Party's current decision, not Accounts' replicated readiness. The server applies name **and eligibility filters before count and paging**.
- Sort normalized display name, then Party ID; duplicate names are normal.

```json
{
  "items": [{
    "partyId": "<guid>", "displayName": "SYNTHETIC Jamie Doe",
    "syntheticDocumentReference": "DEMO-****0421",
    "locality": { "city": "Portland", "country": "US" },
    "maskedReference": "••0421", "eligibility": "Eligible",
    "directoryRevision": 3, "eligibilityDecisionAt": "2026-11-04T15:00:00Z"
  }],
  "page": 1, "pageSize": 20, "totalItems": 1, "hasNextPage": false,
  "freshness": { "kind": "transactional", "checkedAt": "2026-11-04T16:00:00Z" }
}
```

Also add `GET /api/tenants/{tenantId}/parties/{partyId:guid}/summary`, returning the same minimal item and freshness (404 when absent). This permits selected-resource resolution without searching/scanning pages or granting Operations the full profile API. BFF routes: `GET /bff/parties` and `/bff/parties/{partyId}/summary` with the same validated query parameters.

### Storage, roles and freshness

**Owner:** Party. **Shape:** one indexed Marten `PartyDirectoryEntry` document per Party; synchronous transaction-maintained materialized view, **not** a fictitious replayable single/multi-stream event projection or a flat table. Deliberately use a document because display/locality changes come from mutable profiles, not event streams. Registration initializes the document, profile replacement updates display/locality, and the KYC handler updates eligibility in the same transaction that appends `PartyScreened`. Use optimistic concurrency/retry to prevent KYC/profile concurrent updates losing each other's fields. Idempotent registration replays must not overwrite later profile edits.

Display preference: nonblank preferred name, then trading/legal name as appropriate, then the legacy case's synthetic name. Search also matches legal name when preferred name is displayed. Include only primary locality and masked synthetic document reference; no tax ID values, contacts, street address, original document value or full profile. Null locality is legitimate. Keep document-derived reference anchored to the onboarding synthetic document, not a mutable tax identifier. It is for disambiguation, not a unique identifier.

Backfill within Party from current profiles, Party streams and their onboarding cases; initialize missing documents, then reconcile under concurrency checks. Rebuild must preserve latest mutable profiles rather than reconstruct them from old events. Add indexes for query and eligibility; choose the parameterized server-side query supported by installed Marten and test actual generated SQL/search semantics. No new profile/name integration events are authorized by this design.

**Allowed:** `teller`, `customer-service`, `ops`, `auditor`, identically in BFF and new service policy. Operations gets the **minimal directory only**, not a blanket expansion of `PartyProfileRead` or `PartyRead`. No `customer` directory access. Eligibility may remain Pending after registration; an Eligible search result does not guarantee Accounts has consumed `PartyEligibleV1`. Account opening continues fail-closed and may reject until its replica arrives. Do not weaken that guard or infer success from the directory.

## 4. Product-owned metadata and catalog

### Metadata and historical compatibility

Add `productType: "Checking" | "Savings"` and `friendlyCode` (uppercase `[A-Z0-9-]`, 2–20 characters, unique per tenant including retired products). These are display/classification fields, not new interest, fee or overdraft rules. Require them for **new** drafts, extend draft request/idempotency digest, and include them in known-ID and published-list DTOs. Keep name's existing 120-character limit.

Persist metadata as a new Products domain event, e.g. `ProductDisplayMetadataAssigned(productType, friendlyCode)`, appended with drafting. Existing `ProductDrafted(string Name)` and past economics events retain their stored identities and shapes. For existing products, missing metadata remains `null` (displayed as “Type not assigned”) until a Products-owned, idempotent backfill appends assignment events using explicit fixture mapping/operator choice. Never guess Savings from rate/name or silently classify every old product as Checking. Retired codes remain reserved. New metadata fields are **additive optional response members** for legacy data; label `Type not assigned` honestly.

No upcaster is necessary for the new-event approach. If implementation instead adds members to an existing persisted record, missing JSON must deserialize with nullable/default members and replay tests must cover it; a semantic rewrite or renamed event requires an explicit upcaster/type alias and separate review. Do not rewrite stored JSON, change V1 message aliases/constructor requirements, or make old messages invalid.

Publish a separate publisher-owned `ProductDisplayMetadataPublishedV1` in `CoreBanking.Products.Contracts`, carrying `{ tenantId, correlationId, productId, productVersion, name, productType?, friendlyCode?, metadataRevision }`. Publish for each newly published version, and for existing published versions when assigning missing metadata. The metadata revision is monotonic per product and carried on each version's message; economic terms remain immutable and travel in the existing contract. Outbox/transport validation must match existing product provenance checks. Add explicit publish/listen routing and publisher ACL authorization; new DTOs alone do not deliver messages. Duplicate/same-revision payloads are no-ops, conflicting same-revision payloads are rejected, older revisions cannot overwrite newer labels. An old consumer may ignore this new message until upgraded; deploy Accounts consumer support before publisher emission.

### All-status read

`GET /api/tenants/{tenantId}/products/catalog?status=all&query=save&page=1&pageSize=20`

BFF: `GET /bff/products/catalog`. `status=all|draft|published|retired`, default `all`; optional bounded name/code query. One product item, not one row per version:

```json
{
  "productId": "<guid>", "name": "Everyday Checking", "productType": "Checking",
  "friendlyCode": "EVERYDAY-CHK", "retired": false, "status": "Published",
  "versions": [{ "productVersion": 1, "published": true,
    "effectiveFrom": "2026-10-01", "currency": "USD", "annualInterestRate": 0.02 }],
  "latestPublishedVersion": 1, "hasDraftVersions": false
}
```

`Draft` means no published version; a Published product can also have draft versions (`hasDraftVersions`). Retired overrides display status. Published is **not** synonymous with effective on a chosen date: retain the existing `GET .../products?asOf=...` contract unchanged in meaning for account selection. A draft with no terms still appears with `versions: []`. Select a product/version returned by the published-as-of endpoint, never merely a catalog card.

**Owner:** Products. **Projection:** retain existing async single-stream `DepositProduct` document snapshot, extending its event fold for metadata; not multi-stream or flat table. Count/page in the tenant query; no N+1 aggregate loads. All-status and published responses can lag drafting/publishing; use local relevant-event watermark evidence and known-ID detail for immediate command reconciliation. Existing published endpoint's array shape need not change; the new catalog uses the common envelope. **Roles:** `ops`, `teller`, `customer-service`, `auditor` as existing ProductRead; UI product editing remains ops-only. No customer catalog access added.

## 5. Accounts-owned directory and references

### Reference issuance

Issue a **demo display reference**, not a payment/routing/bank account number. Choose four decimal digits `0001`–`9999`, displayed `••1234`, unique and never reused **within a tenant** (including closed accounts); identical suffixes in different banks are allowed. Do not derive four digits from a GUID/hash and claim uniqueness. The 9,999-account demo ceiling is explicit: fail allocation before committing opening if exhausted; a production-scale numbering scheme is outside scope.

Accounts owns a transactional allocator/reservation document with a unique reference index and an account-ID uniqueness constraint. Allocate with concurrency protection in the same transaction as account opening, its existing idempotency receipt and outbox. Append new `AccountDisplayReferenceAssigned(reference)` to the account stream; the opening response may add `accountReference` without replacing `id`. Allocation is a command-side operation, **never a projection side effect**. Retry with the same opening key returns the existing account/reference; no second reservation or event. Existing `AccountOpened` storage/integration contract stays compatible.

Backfill tenant by tenant, accounts ordered by opening timestamp then ID. For each missing assignment, reserve and append under account/allocator concurrency checks; restart and parallel execution must be idempotent. Persist assignments, do not recalculate on every startup or rebuild. Rebuild the directory from assignment events, and reconcile reservations/allocator high-water state before enabling new openings after a restore. Legacy accounts missing a Party/product link remain explicitly incomplete; do not invent one. Until backfill completes, `accountReference: null, referenceStatus: "Pending"`; no decorative suffix masquerading as an issued reference.

### Accounts-by-Party read

`GET /api/tenants/{tenantId}/parties/{partyId:guid}/accounts?page=1&pageSize=20`

BFF: `GET /bff/parties/{partyId:guid}/accounts`. Downstream item:

```json
{
  "accountId": "<guid>", "partyId": "<guid>", "accountReference": "••1234",
  "referenceStatus": "Assigned", "status": "Open", "currency": "USD",
  "productId": "<guid>", "productVersion": 1,
  "product": { "name": "Everyday Checking", "productType": "Checking",
    "friendlyCode": "EVERYDAY-CHK", "metadataRevision": 1, "labelStatus": "Available" }
}
```

**Owner:** Accounts. New slim `AccountDirectoryEntry` is an **inline single-stream document projection** of account opening, reference assignment and lifecycle events. Store immutable product ID/version and Party ID; index Party ID and account reference. Sort reference then account ID, null references last. Do not embed balances/transaction histories; existing balance/transactions reads remain authoritative and async. An account lacking a legacy Party ID is not a match for any Party search. New writes become discoverable on commit; no new async daemon/shard is needed for this directory.

Product labels come from an Accounts-owned `ProductVersionDisplay` document keyed by product/version, fed by the metadata integration event above. It is an **eventually consistent transactional message-handler projection**, not a Marten multi-stream projection over another service's store. Load distinct product/version labels in a bounded batch from the **local** tenant store after paging accounts. Missing label yields `product: { name: null, productType: null, friendlyCode: null, metadataRevision: null, labelStatus: "Pending" }`; do not suppress the account or block money commands. Existing product terms/eligibility replicas remain separate from this display view. Preserve labels for retired products and historical versions.

Party display names are **not replicated into Accounts**. BFF composes the paged result with the one authorized Party summary read (§3), adding `{ party: { partyId, displayName, ...minimalSummary }, ...accountPage }`. It must not page a global account list or join in browser memory. If the summary read fails, surface its error/unknown label rather than return a stale cached name or silently claim no accounts. All calls use the same signed-in token and bank. This is presentation composition, not a distributed transaction.

**Why this split:** product-version labels are stable reference data naturally aligned with Accounts' existing Products replica; local lookup avoids per-account HTTP fan-out. Mutable Party names/locality stay under Party's privacy ownership and out of durable cross-context envelopes. A single Party-summary call adds bounded latency without a name-copy/fan-out repair mechanism. No global cross-service read database is introduced.

**Roles:** `teller`, `customer-service`, `ops`, `auditor`, staff-only service policy (do not reuse AccountRead without excluding customer). **Freshness:** directory `kind: transactional`; each label includes `labelStatus` and metadata revision, not a fabricated global freshness boolean. A committed directory row can have Pending metadata. BFF preserves the Party read's separate evidence. Account creation, current balance projection and metadata arrival are three different observations.

## 6. Finance-owned statement periods and presentation

`GET /api/finance/accounts/{accountId:guid}/statements?page=1&pageSize=20`

BFF mirrors this as `GET /bff/finance/accounts/{accountId:guid}/statements`. An item is:

```json
{
  "accountId": "<guid>", "statementId": "<guid>",
  "periodStart": "2026-10-01", "periodEnd": "2026-10-31", "revision": 1,
  "statementProjectionPosition": 42, "lastStatementProjectedAt": "2026-11-01T04:05:00Z"
}
```

**Owner:** Finance. Query/index existing `StatementReadModel` on AccountId and period dates; one row per statement identity with its current revision, not one row per revision. Sort period end descending, start descending, then statement ID. Keep distinct statement IDs for the same date range visible rather than silently selecting a winner; existing commands do not enforce one ID per account/period. No artifact body in the list. Existing artifact read loads revisions after selection and checks account ID.

**Projection:** existing async single-stream document projection; no new multi-stream rollup or flat table is necessary. A statement stream is one entity even when many statements belong to an account. List-level freshness uses Finance's statement-shard progress against the latest relevant **local** `StatementRevisionIssuedEvent`, following `Features/Statements/GetStatementEndpoint.cs`; per-row position is not the shard watermark. Return freshness even on empty lists. Empty means no projected statements visible, not proof that no issuance is queued or the account does not exist in Accounts. Return 200 empty without reading Accounts' database. Poll for the accepted statement ID; never scan IDs or infer issuance from a date.

**Roles:** introduce FinanceRead = `ops` OR `auditor` at service and BFF. Apply consistently to statement collection/artifact, closed-period read and trial balance. This is an explicit expansion from auditor-only reads so Operations can reconcile its own commands, not a new Finance realm role. Teller/customer-service do not gain Finance reads; auditors remain read-only.

### Commit-safe journal evidence capture (Architect revision)

`AccountingPeriodEvidence` must not treat `max(seq_id)` alone as a committed prefix:
PostgreSQL sequence allocation is not commit order. A lower journal can remain
uncommitted while a higher non-journal event commits. A repeatable-read snapshot
alone would omit that journal yet persist a cutoff that later includes it.

Use a **tenant-local PostgreSQL advisory transaction fence**, not a daemon wait or
sequence-gap timeout. Every application journal writer (opening, deposit/withdrawal,
interest and fee) calls `GLJournalPosting.StartStreamAsync`, taking the shared fence
**before** Marten can reserve event sequences, and holds it through transaction commit
or rollback. Finance has one database per tenant, so the fixed lock key is tenant-local.
All journal cutoff readers use `FinanceJournalFence.TryCaptureAsync`: readiness/close,
statement issue/reissue, and the trial-balance read. They try the exclusive fence
without waiting. Readiness contention returns
`journalsInFlight: true`, `trialBalanceFresh: false`, `trialBalanceBalanced: null`;
receipt/position fields are unobserved, not proof of completion. Close refuses with
an explicit journals-in-flight reason and writes/publishes nothing. Statement issue
and reissue likewise refuse with a retry-after-commit journals-in-flight reason,
without appending or publishing. The trial-balance read reports `IsCurrent=false`
and no observed lines/cutoff when capture is contended.

After acquiring the exclusive fence on a short separate transaction, start the
repeatable-read evidence transaction and capture the cutoff. **Do not establish the
evidence snapshot in the lock-acquisition query**: a writer can commit between that
query's snapshot and acquisition. Then release the fence but keep the captured
snapshot for all evidence reads. All prior journals have committed/rolled back;
subsequent journal writers reserve higher sequences and cannot change this prefix.
Close persists/publishes only the captured cutoff. Statements derive their journal
watermark, opening/movement/closing evidence, matching closed period, and projection
guards from that same captured snapshot. The exclusive lock is disposed before the
statement stream append or save, and the statement path never takes a journal-writer
shared lock while holding exclusive capture. Readiness remains advisory; close
revalidates. No journals are frozen for the period, no cross-service snapshot is claimed,
and direct administrative/test journal inserts must use the same fence if concurrent.

This is deliberately independent of async daemon availability/age-based gap skipping:
projection progress is still a separate freshness precondition, never the source of
commit safety. New journal append paths must use the fenced helper. Any new persisted
journal-derived artifact or journal watermark reader must use the capture helper.

**Audit boundary:** Accruals input-status reads its own `AccrualAccountSnapshot` and
explicitly observed source IDs, not Finance journals or a journal watermark; there
is no cross-database fence or version-as-readiness shortcut. Finance recovery/rebuild
uses Marten projection replay of stored events. `StatementProjection` folds the
already captured immutable revision (including balances); it must not recalculate
from current journals. There is no Finance journal backfill/cutoff builder. Party
and Accounts metadata backfills do not read Finance evidence. Any future Finance
backfill that recalculates persisted artifacts must capture with this protocol.

### Readable statement and Finance-owned balance snapshot (approved)

Brad requires **opening and closing balances** on newly issued statements. Use Party and account/product names as separately sourced current display context, not an immutable historical identity snapshot certified by Finance. The balances, dates, signed movements, currency and revision must come from the **selected Finance statement revision**, never today's Accounts balance or browser guesses. A legacy revision lacking the new snapshot must display **“balances unavailable”**; zero is a valid available balance and must not be confused with null.

#### Ledger source, cut-off and calculation

Extend `StatementIssuance.BuildSnapshotAsync` to construct one named immutable `StatementSnapshot` value containing currency, lines, opening/closing balances, calculation version and the existing event/projection watermarks. Its source is Finance's tenant-scoped `GLJournalPosted` events (`GLJournalTransaction.cs`), not another context's database. No new per-account projection is necessary: the method already loads local journals. `TrialBalanceReadModel` is a tenant-wide GL-account/currency rollup (`Persistence/TrialBalanceProjection.cs`), **not** a per-customer/date balance, so it is only a freshness/balancing guard, never the opening-balance source.

1. Require the matching closed period, a present/current/balanced Finance trial balance, and a Finance opening fact for this account with `SourceFactType == nameof(CoreBanking.Accounts.Contracts.AccountOpened)`. The existing single-currency check alone does not actually prove an opening fact; add this explicit guard. Opening on the first/inclusive last day is supported, opening after period end is rejected. A real zero-funding opening fact supports zero opening/closing balances; absence of an opening fact does not. Preserve accepted legacy nullable source fields without guessing their historical dates: if an account's relevant deposit-liability history lacks business dates or cannot establish the opening provenance, refuse **new balance-bearing issuance** with an actionable evidence error. Previously issued revisions remain readable.
2. After successful exclusive-fence acquisition and snapshot establishment as above,
   capture the highest locally committed `GLJournalPosted` sequence as `W` once, and derive **all** opening, movement and closing data from the same materialized journal set with sequence `<= W`. Keep `EventWatermark = W` and the observed Finance trial-balance progress as `ProjectionWatermark`. Preserve existing freshness/closed-period rules; do not use current time, journal append time, or a watermark from Accounts to select dated transactions. A journal appended after W is excluded even when backdated into this period. No claim of broker quiescence is implied.
3. Select this **account ID and currency across all its product versions** in the tenant store. Keep the statement's existing product ID/version as validated account/product provenance and display metadata, not a filter that silently drops earlier account history. The currently implemented immutable-product account flow has one version; verify the requested product/version against its opening fact. A future product migration needs separate provenance rules, but calculation must not fragment an account's balance by product label. Reject inconsistent currencies rather than combine them.
4. For each selected journal, customer-signed movement is `-SUM(line.Amount WHERE line.Account == "deposit-liability")`. Exclude the paired cash/expense/income legs. **Opening balance** is the sum of these signed values where `BusinessDate < PeriodStart`; **period movements** are the existing signed `StatementJournalLine` entries where `PeriodStart <= BusinessDate <= PeriodEnd`; **closing balance = opening balance + SUM(period line amounts)**. Independently check closing against the direct signed ledger sum through `PeriodEnd` at W. Exactly-on-boundary facts belong to the period, not opening; post-period facts are excluded. Use decimal arithmetic and existing two-decimal journal precision, no floating point, rate recalculation or per-line extra rounding. Do not clamp a negative ledger result to zero.
5. `StatementIssuance.BuildSnapshotAsync` already negates deposit-liability line amounts into customer-signed `StatementJournalLine.Amount`: preserve this sign once. Evidence: `AccountOpenedHandler.cs` and `AccountTransactionPostedHandler.cs` credit deposit-liability for opening/deposits and debit it for withdrawals; `AccrualFactJournalPosting.cs` credits it for interest and debits it for fees. Those accrual facts therefore contribute to the Finance-ledger statement balance as recorded; do not add month-end capitalization amounts a second time or promise equality to Accounts' available/held/capitalized cash balance. Label the statement balance **Finance deposit-liability ledger balance** in technical details. Journal evidence retains source references and trial balance; raw diagnostics stay Development-only/ops.

Example: prior-period opening/deposits net to 500; during period deposit +100, withdrawal −25, interest +2 and fee −1 yield opening 500 and closing 576. An account first opened on PeriodStart for 500 has opening **0**, period opening movement +500, and closing 500 if no other movement. Do not copy `OpeningAmount` into a period-start opening balance regardless of its business date.

#### Persisted revision schema and read model

Keep `StatementRevisionIssuedEvent`'s existing CLR/type identity and positional constructor in `src/CoreBanking.Finance.Service/AccountingPeriod.cs` unchanged. Add a **non-required nullable init member** `StatementBalanceSnapshot? Balances` (default null); its nested new value has `{ openingBalance: decimal, closingBalance: decimal, calculationVersion: 1 }`. Currency, period boundaries and both watermarks remain the event's existing authoritative fields, not duplicated competing values. New `CreateRevisionEvent` writes the snapshot in the **same event append** as its lines, revision, reason and watermark. Validate the named snapshot's currency and the arithmetic invariant before emission. The new service-local value is not a shared integration contract or a constructor-breaking required property.

`StatementArtifact` and `StatementReadModel` retain `Balances` for the current revision and keep every revision's original nullable snapshot in `Revisions`; their folds copy the value from the event, **never recalculate from today's ledger**. `GetStatementResponse` adds current `balances` plus `balanceStatus: "Available" | "Unavailable"`; per-revision rendering derives the same status from that revision's snapshot. The statement list may expose `balanceStatus` for its current revision but need not send monetary totals. New issue/reissue writer rejects missing snapshot; readers/rebuilds accept old revisions with null. Validate snapshot version and equation before a newly written revision is committed. Current fields must be overwritten from each revision even if null, not retain another revision's balances accidentally.

**Additive versioning:** optional `Balances` defaults to null for stored JSON without that member. Do not rename/map the stored event type, alter old constructor parameters, mark the new member JsonRequired, default legacy balances to 0, rewrite event JSON, or run a ledger-querying upcaster. No upcaster is needed or justified: it cannot honestly reconstruct what was known at the old issuance watermark. Preserve the existing event registration and wire identity; `StatementAvailableV1` remains the existing notification with IDs/revision/watermarks, not a second balance authority. Rebuild projections from old+new events so cached current fields synchronize; serializer settings must permit reading absence/ignoring optional fields. The versioning skill's actual **stored-payload** test discipline applies, not just new-type round trips.

#### Initial issuance, reissue and legacy upgrade

Initial `IssueAsync` still makes identical statement-ID/fact replay a no-op; re-running an old issuance does **not** silently upgrade the old artifact or mutate its event. New balances appear only in a newly issued revision. An explicit correction/reissue through the existing Finance handler recomputes **both** balances and lines from Finance's ledger at a new captured W, retains period/account/currency provenance, increments revision, sets `ReplacesRevision` and correction reason, and appends a new snapshot. A backdated pre-period correction can change opening and closing; an in-period correction changes movements and closing. Old revisions/old balances remain immutable, including a legacy revision's null balances. Upgrading a legacy statement requires an explicit reissue and enough dated opening/ledger evidence; otherwise reissue refuses without altering history.

Existing `ReissueAsync` has no retry-key protection and increments a revision for each accepted call. Test its existing semantics and new balance behavior; **do not add a BFF correction button or automatically retry reissue in this scope**. If portal correction is requested later, design consumer-owned stable reissue-operation identity/durable replay protection first. The approved automatic seed must create new revision 1 with available balances and reconcile its arithmetic through the public artifact read. A period's balance remains “as of this revision's Finance watermark”, not proof that future late integration facts cannot arrive.

**Tester balance acceptance (slice 5):** pure arithmetic with deliberately historical business dates unrelated to append time; boundary-day and pre/post-period facts; zero-opening and no-movement periods; deposits/withdrawals/interest/fees and paired legs; another account/tenant/currency isolation; account history across product labels not truncated; missing opening/date/currency and stale/absent/unbalanced trial-balance guard; captured-W exclusion of concurrent later/backdated journals; decimal precision and negative-result preservation; direct-ledger closing invariant; existing initial-issue replay returns no new revision; new and legacy explicit reissues keep prior snapshots unchanged and use fresh W. Load actual old `StatementRevisionIssuedEvent` JSON without Balances, then mixed old/new streams: live artifact, async read, API/null status and projection rebuild must all agree; a real zero must render as a value, not “unavailable”. Verify both banks. No projection or read endpoint queries the ledger to fill a missing snapshot.

## 7. BFF allowlist, operations and authorization

### Role mapping

Presenter labels map to **existing** realm claims: Teller → `teller`, Operations → `ops`, Finance operations → **also `ops`**, Auditor → `auditor`. Fixture users are teller1/ops1/auditor1 for Demo Bank and teller2/ops2/auditor2 for HarborCU. There is no finance1 account or finance realm role. Keep `customer-service` staff reads specified above; `customer`, `accounts-service`, `finance-jobs` get no portal staff access. Do not relabel an auditor as a Finance writer.

### Explicit forwarding matrix

`{t}` is inserted by BFF, never accepted as a browser tenant selector. Each row is an exact method/resource template with typed IDs and an allowlisted query schema, **not** permission to forward an arbitrary prefix. Authorization must be enforced downstream too.

| Browser BFF route | Downstream / owner | Human roles | Change |
|---|---|---|---|
| GET `/bff/parties` | GET `/api/tenants/{t}/parties` · Party | teller, customer-service, ops, auditor | New bounded query parser/allowlist |
| GET `/bff/parties/{id}/summary` | GET `/api/tenants/{t}/parties/{id}/summary` · Party | same | New minimal read; no profile expansion |
| GET `/bff/parties/{id}/accounts` | GET `/api/tenants/{t}/parties/{id}/accounts` · Accounts + one Party summary HTTP read | same | New composed read |
| GET `/bff/products/catalog` | GET `/api/tenants/{t}/products/catalog` · Products | same | New; keep as-of published route separate |
| GET `/bff/finance/accounts/{id}/statements` | GET `/api/finance/accounts/{id}/statements` · Finance | ops, auditor | New collection |
| GET existing statement artifact, `/bff/finance/trial-balance` | Existing Finance artifact/trial-balance routes | ops, auditor | Expand both BFF and service read policy |
| POST `/bff/accounts/{id}/deposits` | POST `/api/accounts/{id}/deposits` · Accounts | teller | Existing, keep stable key |
| POST `/bff/accounts/{id}/withdrawals` | POST `/api/accounts/{id}/withdrawals` · Accounts | teller | New forwarding, existing service |
| POST `/bff/ops/eod` | POST `/api/ops/eod` · Finance | ops | New BFF; add durable HTTP idempotency downstream |
| GET `/bff/ops/eod/{jobId}` | GET `/api/ops/eod/{jobId}` · Finance | ops | New BFF; preserve existing job authorization |
| POST `/bff/accruals/daily` | POST `/api/tenants/{t}/accruals/daily` · Accruals | ops | New BFF/client/reference |
| POST `/bff/dev/accruals/month-end` | POST `/api/dev/tenants/{t}/accruals/month-end` · Accruals | ops, **Development only** | Conditionally mapped and allowlisted |
| POST `/bff/finance/periods/close` | POST `/api/finance/periods/close` · Finance | ops | New forwarding |
| GET `/bff/finance/periods/{periodId}` | GET `/api/finance/periods/{periodId}` · Finance | ops, auditor | Add BFF + expand existing service policy |
| POST `/bff/finance/statements` | POST `/api/finance/statements` · Finance | ops | New forwarding |
| GET `/bff/accruals/accounts/{accountId}/input-status` | GET `/api/tenants/{t}/accruals/accounts/{accountId}/input-status?businessDate=...&sourceEventIds=...` · Accruals | ops | New bounded consumer-input evidence read |
| GET `/bff/finance/periods/{periodId}/readiness` | GET `/api/finance/periods/{periodId}/readiness?periodStart=...&periodEnd=...` · Finance | ops, auditor | New necessary operation evidence read; see below |

Add an `accruals-api` HttpClient pointing at `http://accruals-service` and Aspire reference; same no-redirect and bounded timeout rules as existing clients. Allowlist entries must bind to **target client plus method/path**, not just a path globally. Validate query keys/types/enums/lengths and reject unknown/duplicate parameters; re-encode canonical values. Reject encoded path separators, path traversal, foreign tenants, absolute URLs and arbitrary hosts. Keep product catalog literal routing distinct from GUID product detail.

Month-end must be mapped **only** when BFF `Environment.IsDevelopment()` AND the Accruals endpoint is in Development. Add an environment-aware allowlist decision; a config flag/URL/body cannot enable it outside Development. Production/Staging return no mapped business route (404; never SPA fallback HTML). Reject direct forwarding even if a caller bypasses route lookup. Backend already guards registration in `src/CoreBanking.Accruals.Service/Program.cs:110-111`; preserve it. Do not add a generic `/bff/dev/{**path}` or expose the other fault-control endpoints. Report environment capabilities in the signed-in session for UI convenience only.

### Write payloads and genuine outcomes

- **Deposits/withdrawals:** `{ amount, currency, businessDate }`; unchanged Accounts domain validation for positive two-decimal amounts, currency, state, holds and available funds. Return transaction ID. Poll existing transactions read for that ID, not balance changes alone. The previously accepted lack of demonstrated concurrent available-funds safety remains a limitation; this scope does not claim to fix/prove it.
- **EOD:** browser submits no tenant; BFF sends `{ tenantId: t }`. Current service returns `202 { jobId, tenantId, accepted }`. **Important:** `EndOfDayRunHandler.cs` records only `EndOfDayRunStarted`; GET returns identity/audit facts, not an accrual/capitalization/close pipeline status. UI says “Accepted” then “Start recorded”, not “Day closed/completed”. A temporarily missing job is unobserved, not failed. EOD currently allocates a new job on every HTTP call; add a tenant/actor/operation/key receipt atomically with the outbox so exact HTTP retries return the same job. The BFF still forwards a human token; existing Finance-owned `FinanceJobsIdentityProvider` obtains service provenance internally. No service credentials in BFF.
- **Daily accrual:** `{ businessDate, timeZoneId: "America/New_York", runKey: "{t}:{yyyy-MM-dd}:Daily:calc-v1", calculationVersion: 1 }`. Generate/validate the canonical run key, not arbitrary IDs typed by staff. Existing endpoint returns `202 { runKey, status: "queued" }`, not completion. Preserve existing per-date locks/calculation version behavior.
- **Month-end:** `{ businessDate }`, a completed calendar month-end, no later than current New York business date. Existing response `{ periodId, runKey, businessDate, status: "queued" }`. The period ID is `PeriodCapitalizationIdentity.PeriodId(rootRunKey)` (`src/CoreBanking.Accruals.Contracts/V1/PeriodCapitalizationCompletedV1.cs`); **reuse that exact ID for Finance close**, not a random GUID. Capitalization receipt matching depends on it.
- **Period close:** browser `{ periodId, periodStart, periodEnd, correlationId }`; BFF supplies canonical `tenantId`/contract version and forwards the consumer-owned `CloseAccountingPeriodV1` shape. Existing result `202 { periodId, status: "queued" }`; GET closed period confirms persistence. `AccountingPeriodCloseHandler.cs` requires every daily product/currency completion (or all supported empty currencies), capitalization receipts for that period ID, current balanced trial balance. UI cannot override these preconditions or mark close successful on 202.
- **Statement issuance:** browser `{ statementId, accountId, productId, productVersion, periodStart, periodEnd, correlationId }`; stable IDs selected/retained from account and period, BFF supplies tenant/version. Existing result `202 { statementId, status: "queued" }`. Finance requires a matching closed range, consistent account/product journals and fresh balanced trial balance (`StatementIssuance.cs`). Poll statement collection/artifact for accepted ID and revision. Initial issue replays with identical identity/facts are no-ops; correction/reissue is not authorized by this scope. Never auto-generate a new statement ID on an ambiguous retry.

Add the **Finance readiness read** because existing endpoints cannot demonstrate receipt arrival for daily/capitalization from the portal. Return `{ periodId, periodStart, periodEnd, missingDailyCompletions: [{ businessDate, productId, productVersion, currency }], missingCapitalizationCurrencies, trialBalanceFresh, trialBalanceBalanced, journalsInFlight, closed, checkedAt }`, with explicit empty-batch expectations and positions from Finance. Build from Finance-local opening journals, completion receipts and trial-balance/period evidence already used in `AccountingPeriodCloseHandler.cs`; factor shared owner-side validation/evidence, do not independently reimplement a competing close rule. It is a synchronous bounded query over local documents/events (not a new event projection); no Accruals database read. Missing receipts mean **not yet observed**, not necessarily failed; balanced/fresh must be false/unknown when evidence is unavailable. The commit-safe journal fence in §6 also applies here: `journalsInFlight: true` means not ready, with receipts/positions unobserved until retry. It is advisory at one instant: close revalidates transactionally. This read does not prove a distributed snapshot or that more broker facts cannot arrive. EOD is not a substitute for this evidence.

### Accruals input-evidence read (required orchestration barrier)

`GET /api/tenants/{tenantId}/accruals/accounts/{accountId:guid}/input-status?businessDate=yyyy-MM-dd&sourceEventIds=<comma-separated-guids>`; BFF route is in the matrix above. **Owner:** Accruals; **roles:** ops, identically enforced in service/BFF. **Storage:** synchronous query of its existing transaction-maintained `AccrualAccountSnapshot` document, not a new single/multi-stream or flat-table projection. Evidence: `AccrualAccountSnapshot.cs` and `Features/{RecordAccountOpening,RecordAccountTransaction}.cs` already retain opening terms, dated inputs and source event IDs. No Accounts database query.

Return `{ accountId, openingObserved, openingBusinessDate, openingBalance, productId, productVersion, currency, terms, observedSourceEventIds, missingSourceEventIds, checkedAt }`. `openingBalance` and `terms` are Accruals' exact immutable AccountOpened snapshot, not values fetched from Accounts or Products. Missing snapshot gives 200 with `openingObserved: false`, null opening fields (including `openingBalance` and `terms`) and all requested IDs missing: this is an observation endpoint, not proof the account is nonexistent. If the opening is observed but immutable terms are absent, return the available opening evidence and `terms: null`; consumers must treat it as incomplete rather than as an absent opening. The `businessDate` must be explicit; report only requested sources recorded for that date or earlier. Validate one CSV parameter with at most 100 unique GUIDs and a bounded encoded length; empty list checks opening/terms only, never “all inputs are current”. Do not return all transactions or expose this as a customer balance API.

The orchestrator obtains the finite expected input set from known opening/transaction responses and Accounts' existing transaction read (`SourceEventId`), checks the exact opening date, balance, full immutable terms, product/version and currency against the fixture, then waits for **each** requested source to be present in Accruals before dispatching that dated run. A delayed opening is not confirmed until this public Accruals evidence matches; a mismatch refuses before any daily batch can lock inputs. Before capitalization, also reconcile posted accrual source IDs through month-end. A maximum observed stream version is not a contiguous-delivery guarantee; do not use max-version alone as a barrier. This is a fixed fixture-input barrier, not a global quiescence guarantee for concurrent users. If more than 100 expected sources exist, use bounded batches; every batch must pass. Any unknown expected source means unresolved, never “ready” after a timeout.

### CSRF, replay and response handling

Every browser write, including empty-body triggers, requires the existing session-bound `X-CSRF-TOKEN`; native logout retains its protected form POST. Never put CSRF or bearer tokens in links, localStorage or handoff URLs. Reacquire CSRF after sign-in changes.

Require one `Idempotency-Key` of 1–128 printable non-space ASCII characters on all new portal financial/process writes. Reuse existing Accounts protection. Header forwarding alone **does not create** downstream idempotency: EOD needs the new durable receipt above. Daily/month-end use existing deterministic run keys; close/issue use stable IDs plus immutable facts; document/test these as their actual replay guarantees. For those process endpoints add a durable tenant/actor/operation/key/request-digest admission receipt with atomic outbox publication so changed facts under a reused key return 409 synchronously and duplicate accepted submissions do not enqueue again. Receipts store accepted IDs/status, never a fabricated completion result. Retention covers the local demo lifetime; do not expire receipts while retaining commands whose key might be reused. Canonical request digest includes all semantic fields and caller-supplied correlation ID, which remains stable on retry.

Keep the exact reviewed body/key/IDs after 502/504/network interruption, sign-in expiry or any unknown outcome. Reconcile under the same bank/account before an explicit same-key replay. Never automatic POST retries or a fresh key after a timeout. Fresh pre-execution 400 validation errors may be edited only if there was no prior unknown outcome. UI must distinguish received 202, observed committed facts, local read staleness and “no terminal result available”; error-queue outcomes are not exposed by the current APIs.

BFF must preserve JSON/problem bodies and status. Extend its selective response handling to translate trusted relative `Location` values into the matching `/bff/...` route (not an internal hostname), or provide the documented typed response IDs for polling; do not assume today's helper forwards Location. Never follow redirects, forward cookies/credentials to arbitrary URLs, or accept downstream untrusted absolute locations. Keep accepted IDs even when polling is stale/404; use bounded polling with a visible unresolved state.

## 8. Historical demo seed — per tenant, resumable, honest

Provide a **Development-only, versioned demo fixture runner**, orchestrating service HTTP interfaces after Aspire readiness; it is not BFF business logic and has no access to context databases. Use provisioned local fixture identities for each step via existing local-demo authentication configuration; never embed/export credentials or place tokens in artifacts/logs. Do not add a seed endpoint callable in Production. Existing `tests/CoreBanking.Tests/FinanceAccrualsProductionHttpFixture.cs` directly seeds Finance events for isolated HTTP tests; that is **not** an existing runtime historical account seed and is not sufficient for a navigable cross-context demo.

Seed a separately named historical Party/account for **each** bank (e.g. SYNTHETIC Jamie Doe), published Checking product, account reference, and one October 2026 statement. Use an immutable `portal-history-v1` fixture namespace including tenant in every key; deterministic Party/product/account IDs come from their existing idempotent create routes/returned IDs, statement ID from the fixture namespace. Use USD for Demo Bank, CAD for HarborCU. Store no personal data beyond synthetic fixtures.

1. Register the synthetic Party with minimal synthetic profile/locality; wait for Party eligibility and Accounts opening eligibility (bounded same-key retry on a known precondition rejection only).
2. Draft the fixture product with code/type, define version 1 effective 2026-10-01, publish it. Reconcile known-ID detail and integration-label readiness before opening. Use economic terms appropriate for visible interest, no distracting fees.
3. Open historical account as of 2026-10-01 with $500 equivalent, stable opening key. Optional deterministic Oct 2 deposit/Oct 3 withdrawal demonstrate movements, each with a separate stable key and confirmed transaction ID. This is a separate account from the presenter's newly opened account.
4. After confirming dated inputs have reached the relevant consumers, run every October daily date with its canonical run key, waiting for Finance receipt evidence. Run 2026-10-31 capitalization; wait for its receipts/readiness and current Finance trial balance. **Do not start a batch before input replication:** existing accrual batches lock their selected inputs; merely rerunning the same run key does not recalculate missed facts. Use the specified Accruals input-evidence read against the finite expected source-ID set before dispatch, not a sleep or queue-empty guess. This is an explicit acceptance dependency of the seed slice.
   The opening-evidence gate compares the exact serialized `AccountProductTermsSnapshotV1` shape, including nested `productId`, `productVersion`, and every economic term. The product-version creation request remains the separate economics-only contract. Tests must cover the real serialized Accruals HTTP response/schema as well as delayed wrong-balance and wrong-terms evidence.
5. Close October using the capitalization-derived period ID; wait for closed-period read. Issue the fixed statement ID for the historical account/product/range; wait for the statement list and artifact revision 1 with fresh projection evidence.
6. Mark the runner successful only after all public reads resolve under both banks. Re-run checks existing IDs/results and resumes incomplete stages; it never duplicates opening funding, transactions, periods or statements. Test crash/restart between each accepted command and observation. A changed fixture definition requires a new seed version, not mutation of a finished historical statement.

October 2026 is completed at the design date; it replaces the mockup's explicitly illustrative future-November statement. Refuse future month-end; do not change production clock/validation. Document the fixture date requirement if run before November 2026. A synthetic historical business date is not a historical append timestamp: artifact issuance/processing time remains actual time. Label this account/period as prepared historical demo data, not a consequence of today's onboarding/EOD.

On an already used tenant, check for existing conflicting close/run facts before modifying anything. Refuse with an actionable reset/new-fixture-version instruction instead of silently reusing incompatible date locks or overwriting artifacts. New operational accounts/late facts after a close are an existing demonstration limitation, not addressed by cosmetic UI. Seed the historical fixture before the interactive workflow on fresh demo databases.

## 9. Presenter overview and secure separate windows

Recommend **three persistent browser profiles**, one each for Teller, Operations (including Finance operations) and Auditor. Open the same portal origin separately in each and sign in with that role's fixture identity. A presenter overview provides ordinary task links, bank instructions and the **expected role**; each destination displays actual `/bff/session` identity and refuses wrong-role actions. Link text cannot choose an authenticated role. Browser links cannot reliably select a named browser profile: document one-time profile setup/manual open, not a fake “launch authenticated Auditor” button.

Separate windows/tabs in one normal profile share the portal cookie and Keycloak SSO cookie: a second sign-in can replace the role for **all** those tabs. The existing model has one cookie scheme/name and server-held ticket reference per browser cookie jar (`Program.cs`, `DistributedCacheTicketStore.cs`); although the store holds many tickets, there is no tab-bound role-session selector. Multiple incognito windows in one browser can also share an incognito cookie jar. Profiles (or truly isolated browser contexts in tests) are the simplest secure choice; do not implement per-role cookies, tab tokens, multiple portal origins or service-role impersonation for this demo.

A bank change requires sign-out including Keycloak's existing logout confirmation, then a new bank sign-in in that role profile; alternatively use additional bank-specific profiles. Handoffs may copy only safe synthetic resource IDs and task instructions, never tokens/CSRF/session IDs. Destination resolves IDs under its own signed tenant and re-reads labels; a foreign-bank ID never switches bank. Clear client selections on any detected session/bank change. Server restart loses in-memory tickets and requires sign-in; access-token expiry can end BFF use before the eight-hour cookie expires. Presenter's overview must not claim profiles eliminate expiry, replace CSRF checks, or create one atomic multi-role workflow.

## 10. Ordered implementation slices and Tester acceptance

Keep feature request/response/endpoint files in the owning context's `Features/` with projection/domain types beside existing types. No repositories, shared read-model service or cross-context application layer. Each slice must land with its own focused tests before the next dependent slice; never gate validation on having the redesigned UI first.

| Order | Independently demonstrable deliverable | Tester expectations |
|---|---|---|
| 1 | Contract/policy scaffolding only: owner-local lookup DTOs, new named policy definitions, metadata integration DTO and compatibility fixtures (exact scope below) | DTO shapes/null semantics and role-policy unit matrix; realm fixtures unchanged, existing policy behavior unchanged; old integration wire aliases/constructors and actual stored statement JSON fixtures preserved. No endpoints, stores/projections, publishers, policy remapping or new profile/name messages. |
| 2 | Party directory, known summary and backfill | Duplicate names, preferred/legal-name match, accents/casing policy, masked/null secondary fields, eligibility before paging/count, boundaries/unknown filters; registration/profile/KYC concurrency and idempotent retry; backfill/reconcile preserves current profiles. Assert Ops sees minimal directory but not full profiles; customer denied. |
| 3 | Product metadata/code reservation, all-status catalog, publisher/backfill | Draft with no versions, published with unpublished version, future-effective and retired states; stable page ordering; actual query execution; legacy product null metadata; unique code race/retirement; async pause/stale/empty progress; publication/outbox routing and duplicate/out-of-order metadata. Existing as-of selection/economic terms unchanged. |
| 4 | Accounts references + directory + local metadata consumer | Concurrent reference allocation/replay/backfill/restore/exhaustion, tenant-local uniqueness and cross-tenant reuse; one reference per account, stable after rebuild/close; directory read-after-commit; metadata arriving before/after account, pending labels, conflicting/out-of-order versions; no extra economic mutations or balance-currentness claim. Both-bank no-account and legacy incomplete-link cases. |
| 5 | Finance balance-bearing revision/artifact (§6), statement collection + FinanceRead + Finance/Accruals evidence reads | Async paused/caught-up/empty lists, account filtering, revision update, duplicate period identities preserved, tenant isolation; ops/auditor reads, auditor writes forbidden. Readiness reports missing daily/empty-currency/capitalization receipts, stale/unbalanced trial balance and journals in flight; close refuses an invisible lower reserved journal, then includes it after commit. Fence tests cover rollback, tenant isolation and blocking before sequence reservation; close still revalidates. All §6 balance snapshot/legacy/reissue/watermark tests; opening + signed period movements = closing, never a read-time guess. Source amounts/signs match real artifact. Accruals input evidence checks exact IDs/date/terms, missing opening and out-of-order arrival; a high version alone is never readiness. |
| 6 | BFF read allowlist and Party-summary composition | Test every method/client/path/query entry and negative combinations, foreign tenant, malformed IDs, duplicate/unknown/encoded query attacks; no open proxy or URL-based tenant change; independent freshness preserved, failed summary not “no accounts”; no-store and expired-token behavior. This completes the **read-API gate** before real redesigned UI work. |
| 7 | Withdrawal + process BFF routes, Accruals discovery, replay receipts, Development gate | All-role positive/negative matrix in BFF and direct APIs; CSRF missing/wrong/session-switched; exact key/body retries, changed body 409, concurrency and timeout/restart return same IDs; 202 never completion. Test EOD only-start semantics. Run Production/Staging hosts and prove month-end absent at BFF **and** service, even with flags/forged requests; no SPA fallback success. |
| 8 | Historical fixture runner and deterministic input-readiness barriers | Fresh both-bank seed; rerun/crash-resume no extra monetary facts/revisions; input replication deliberately delayed before daily batches; October range, actual capitalization period ID, available snapshotted opening/closing balances and statement freshness confirmed through HTTP. Reject conflicting pre-existing runs/future dates; no Production seed activation. Runtime evidence must not rely on the isolated Finance HTTP seed fixture. |
| 9 | Revised task portal, presenter overview and operations flows | Implement Designer's revised mockup only now. Keyboard/labels/focus/loading/empty/stale/error; no typed IDs; separate browser-profile role handoffs, wrong-role/tenant rejection, pending key preservation, zero opening funds and suggested $500, transaction observation, monthly prerequisites, selected-revision opening/closing balances, legacy “balances unavailable”, seeded statement vs newly opened account honestly separated. Browser checks in both banks. |

### Slice 1 — exact Backend start scope

This is a **contract/policy scaffolding slice**, not premature implementation of slices 2–9:

1. Define typed, context-owned HTTP DTOs in each service's feature area for Party directory/summary, Products catalog, Accounts directory/product label, Finance statement collection/readiness and Accruals input evidence. Include the specified bounded paging/filter enum and local freshness/null semantics. These are HTTP DTOs in their owner services, **not** new cross-context contracts or a shared banking read assembly. Account and statement DTOs use real nullable metadata/balance availability, never fixture values. Reuse existing suitable types rather than adding a duplicate artifact response; its actual endpoint expansion belongs to slice 5.
2. Add **named new policy definitions** in the existing ServiceDefaults authentication setup: minimal staff directory/account directory (`teller`, `customer-service`, `ops`, `auditor`) and FinanceRead (`ops`, `auditor`), preserving authenticated bank/issuer/canonical-tenant/route assertions. BFF can define matching names/helper definitions without mapping routes. Do **not** attach them to existing APIs or broaden PartyProfileRead, AccountRead, ProductRead, Auditor, StaffRoles/KnownRoles yet; Finance route remapping is slice 5/6. No new realm role/user, callback, cookie or token flow.
3. Add the **single** new `ProductDisplayMetadataPublishedV1` DTO to `CoreBanking.Products.Contracts` with §4 fields, publisher-owned version/unique wire identity, JSON round-trip/nullable legacy metadata tests. No publish/listen configuration, broker ACL change or message handler yet (slices 3/4). Existing Products/Accounts contracts and pinned aliases stay unchanged.
4. Capture representative **pre-change stored** `ProductDrafted`, local `AccountOpened` and `StatementRevisionIssuedEvent` JSON fixtures/tests, distinguishing local account event from same-named integration message. Preserve constructors/wire identities and old statement absence of Balances. Freeze the §6 optional balance design in test expectations/DTO review; do **not** modify the persisted event, `CreateRevisionEvent`, artifact/projection or ledger calculation until slice 5. Compatibility fixtures validate today's shape and are reused when fields are added, not tests that prematurely assert a nonexistent implementation.
5. Add focused DTO/policy/contract tests: roles/unknown or mismatched issuer/tenant, allowed same-bank resources, nullable metadata, paging/error shapes and preserved old JSON. Build touched projects and run `CoreBanking.Contracts.Tests` plus the focused authentication/fixture tests. No runtime routes exist to endpoint-test in this slice; full two-bank HTTP authorization tests accompany each later route slice. Deliver an inventory of types/policy names and test results so Tester can target later implementation.

**Explicit exclusions:** no `Features` endpoint handlers/routes, projection registration, schema/index/backfill/allocator, balance writer/event edits, existing service role expansion, BFF forwarding/client or Aspire reference, durable replay receipts, seed runner, client/mockup implementation. Finish slice 1 without changing existing running API behavior. The later slices remain independently testable and carry their full integration acceptance.

Run smallest existing test groups first (`CoreBanking.Contracts.Tests`, relevant `CoreBanking.Tests` context/production HTTP tests, `CoreBanking.Portal.Tests` and client tests). Use tracked delivery/projection waits and explicit readiness evidence, not fixed sleeps; then targeted cold Aspire end-to-end runs. Build and live Aspire validations sequentially, not concurrently against the same output folders. This document-only delivery changes no `src/` or `tests/` and does not claim any new endpoint is already tested/implemented.

## 11. Recorded decisions and implementation risks

**Accepted by Brad on 2026-11-04** (authoritative record: `.squad/decisions/inbox/brad-jolicoeur-via-copilot-spec-07-decisions-816de763.md`; no unanswered approval gate remains):

1. **Finance identity:** reuse existing `ops` for Finance writes/read-back; presenter label **“Operations / Finance”**. No new Finance realm role or user.
2. **References:** four digits and the **9,999-per-tenant, never-reuse** demo ceiling are accepted, including closed accounts. Transactional allocation remains mandatory; no collision-prone hash shortcut.
3. **Statements:** opening and closing balances are **required**. Implement §6's Finance-ledger/watermark snapshot in new statement revisions before displaying balances in the real portal; legacy revisions lacking snapshots show **“balances unavailable”**, never guessed zero/current Accounts values. Explicit Finance reissue can add a new balanced snapshot without rewriting old events. Historical name snapshots are not added by this balance scope.
4. **Historical setup:** automatic/resumable **Development-only** setup through real service flows and input barriers, **October 2026** stable historical period; an explicit preparation step is allowed if replay is slow. No forged close/statement events or production clock bypass.

**Implementation risks (not open approval questions):** metadata routing/ACLs and replay; concurrency-safe mutable Party maintenance; conservative tenant-wide statement watermark freshness; Finance readiness observes committed local facts, not broker in-flight delivery; dated opening provenance may be absent in legacy ledgers and must fail new issuance rather than invent balances; Finance deposit-liability balances include accrued interest/fees and are not Accounts available-funds balances; capture one immutable W for opening/movements/closing and retain it on each revision; current terminal-failure endpoints do not exist and existing reissue has no retry protection; finite-source Accruals input barriers must precede input-locking batches. A future unified process dashboard or portal reissue action needs explicit owner-side lifecycle/replay contracts. Do not expand this scope into EOD scheduling, historical PII propagation or claims of production banking correctness.
