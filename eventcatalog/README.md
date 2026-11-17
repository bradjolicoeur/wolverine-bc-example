# Core Banking EventCatalog

This EventCatalog project documents the synthetic, local-only core banking
example in the parent repository. Its architecture, integration contracts,
routes, and business flows are grounded in the checked-in source.

The catalog covers Party & Onboarding, Products, Accounts, Accruals, and
Finance. It distinguishes routed contracts from defined-but-unrouted
contracts, and distinguishes RabbitMQ integrations from HTTP and local
Wolverine messaging. Finance's EOD operation is an audit record, not
whole-bank EOD orchestration.

This is teaching material, not production banking software. It makes no
production security, accounting-control, regulatory, or compliance guarantees.

## Business dictionaries, data and flows

Each bounded context page links to its own ubiquitous-language dictionary
and source-backed entity map. The model pages document representative
aggregates and read models, not every implementation class. The four business
flows include handler-based transformation tables and synthetic
before/after examples; those tables are explanatory documentation, not
executable lineage.

| Context | Dictionary | Entity resources |
|---|---|---|
| Party & Onboarding | [`ubiquitous-language.mdx`](domains/CoreBanking/subdomains/PartyOnboarding/ubiquitous-language.mdx) | [`Party`](domains/CoreBanking/subdomains/PartyOnboarding/entities/Party/index.mdx), [`OnboardingCase`](domains/CoreBanking/subdomains/PartyOnboarding/entities/OnboardingCase/index.mdx), [`PartyProfile`](domains/CoreBanking/subdomains/PartyOnboarding/entities/PartyProfile/index.mdx) |
| Products | [`ubiquitous-language.mdx`](domains/CoreBanking/subdomains/Products/ubiquitous-language.mdx) | [`DepositProduct`](domains/CoreBanking/subdomains/Products/entities/DepositProduct/index.mdx) |
| Accounts | [`ubiquitous-language.mdx`](domains/CoreBanking/subdomains/Accounts/ubiquitous-language.mdx) | [`DepositAccount`](domains/CoreBanking/subdomains/Accounts/entities/DepositAccount/index.mdx), [`AccountBalanceReadModel`](domains/CoreBanking/subdomains/Accounts/entities/AccountBalanceReadModel/index.mdx) |
| Accruals | [`ubiquitous-language.mdx`](domains/CoreBanking/subdomains/Accruals/ubiquitous-language.mdx) | [`AccrualAccountSnapshot`](domains/CoreBanking/subdomains/Accruals/entities/AccrualAccountSnapshot/index.mdx), [`AccrualBatch`](domains/CoreBanking/subdomains/Accruals/entities/AccrualBatch/index.mdx) |
| Finance | [`ubiquitous-language.mdx`](domains/CoreBanking/subdomains/Finance/ubiquitous-language.mdx) | [`GLJournalTransaction`](domains/CoreBanking/subdomains/Finance/entities/GLJournalTransaction/index.mdx), [`StatementArtifact`](domains/CoreBanking/subdomains/Finance/entities/StatementArtifact/index.mdx) |

All 29 public command/event contracts have an illustrative JSON Schema and
synthetic payload example in their message resource directories. The schema
pages link back to authoritative C# contract files; schemas are documentation
shapes, not runtime-generated contract artifacts.

The four journeys are in
[`domains/CoreBanking/flows/`](domains/CoreBanking/flows/):
onboarding/account opening, account servicing/ledger posting,
accrual/capitalization, and period close/statements.

## Run locally

From this directory, install the pinned dependencies and start EventCatalog:

```sh
npm ci
npm run dev -- --port 18089 --host 127.0.0.1
```

In the parent repository's Development Aspire AppHost, EventCatalog is
started automatically on `http://localhost:18089`. Resource documentation
lives under `domains/CoreBanking/`; the source repository and architecture
walkthroughs are linked from the relevant pages.

## Ownership

The five bounded contexts are owned by `party-onboarding-team`, `products-team`,
`accounts-team`, `accruals-team`, and `finance-team`. Their ownership includes
each context's service, messages it publishes or handles, data stores, and
context-specific channels. Cross-context channels and business flows list every
participating context team. The parent Core Banking domain and shared
CritterWatch infrastructure remain owned by `project-maintainers`. These are
catalog ownership labels, not claims about named people or a production
organization.

`homepageLink` in `eventcatalog.config.js` is the catalog's own origin
(`http://localhost:18089`), not the source repository URL. EventCatalog also
uses it as Astro's `site` when validating built links. Keep repository links
in resource documentation and `editUrl`; if the catalog is deployed elsewhere,
set `homepageLink` to that deployment's URL.
