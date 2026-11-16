# E10-S2 first-account walkthrough

**Validated:** 2026-10-30

**Result:** Passed the first-account walkthrough against the directly started
AppHost. This does not validate the other walkthroughs or close E10-S2.

**Current projection expectation (2026-11-14):** Account opening now appends
both `AccountOpened` and `AccountDisplayReferenceAssigned`. The balance
projection watermark therefore reaches stream version 2 after opening; the
reference-only event does not create a monetary transaction or change balances.
The version 1 / position 1 value in the historical evidence below predates this
projection behavior and is not the expected value for a fresh run today.

## Runtime and data provenance

Before startup, ports `18080–18087` had no listeners and `podman ps -a` showed
no containers. The first, nonstandard `--no-launch-profile` invocation reached
the services but Finance and Accruals returned HTTP 500 from `/health`; that
owned process was stopped normally and its containers were gone afterward.
The documented `dotnet run --project src/CoreBanking.AppHost` command, with the
README's Podman runtime settings and launch profile, then started the validation
AppHost. Keycloak discovery and health checks for Accounts, Finance, Party,
Products, Accruals, and CritterWatch all returned HTTP 200.

This was both a new AppHost process and fresh data for this validation, not a
fresh process over an already-running database: the initial container inventory
was empty, and the successful run created its own PostgreSQL container and
generated storage volume (volume creation reported 2026-10-30 16:43:32 EDT).
The AppHost was stopped normally after evidence capture; it removed its
session-lifetime containers and generated volume. No pre-existing data or
volume was reset or manually deleted.

Cleanup used the tracked shell session for the validation-owned process. After
stop, ports `18080–18087` had no listeners, `podman ps -a` was empty, and the
generated database volume no longer existed. No unrelated process or container
was stopped.

Fixture credentials were read in memory from the checked-in disposable
`demobank` realm fixture and exchanged directly with local Keycloak. Token
responses, passwords, bearer headers, and connection strings were not printed
or persisted. In-memory claims matched `tenant_id=demobank`,
`aud=core-banking-api`, and the expected `teller` / `ops` roles.

## Direct walkthrough evidence

Requests were sent sequentially to the actual local service endpoints with a
new run ID, `e10-s2-20261030-5e0fc7f9`; this was not an Aspire test proxy or an
integration-test substitute.

| Step | Result |
| --- | --- |
| 1. Register Party | HTTP 201; Party `fdbf77cb-1aac-62e4-ab1d-7d2fb4dadb10`; onboarding case `006a2b64-bdd5-4987-8a67-92e96e53e51b`. |
| 2. Onboarding gate | HTTP 200, `Eligible` / `SYNTHETIC_APPROVED`; `lastUpdatedVersion=2`, `lastUpdatedPosition=4`. |
| 3. Draft product | HTTP 201; product `eac9e4b9-02f1-9566-b9e1-029003283add`. |
| 4. Read product aggregate | HTTP 200; fresh draft had `versions=[]` and `retired=false`. |
| 5. Define product terms | HTTP 201; version 1, USD, effective 2026-01-01, annual rate 0.025, `Actual365`, `ToEven`, zero monthly fee. |
| 6. Publish | HTTP 200. |
| 7. Catalog gate | HTTP 200; this product's version 1 appeared as published and not retired with matching terms. |
| 8. Open account | HTTP 201 on the claim-resolved `POST /api/accounts` route; account `cfe66ee5-663f-5e39-bdf0-a247d9ae0471`; no eligibility retries. |
| 9. Balance projection | Historical capture: first read HTTP 404, then HTTP 200; USD/Open, current and available balance 125.50, held amount 0, `streamVersion=1`, `projectionPosition=1`. A fresh run now reports stream version 2 after the reference-only assignment. |
| 10. Finance journal | HTTP 200; journal/account IDs matched; USD `synthetic-cash` +125.50 and `deposit-liability` -125.50, total zero. |

The owned PostgreSQL instance was queried in memory through its exact container
ID after the HTTP sequence. In `accounts-demobank`, the account stream had
`seq_id=1`, `version=1`, event type `account_opened`. In `finance-demobank`,
the same account-ID stream had `seq_id=1`, `version=1`, event type
`gl_journal_posted`. These event rows and the balance watermark establish the
account-open fact, the Finance handoff outcome, and the asynchronous balance
projection for this tenant.

## Deviation and limits

The walkthrough file originally posted account opening to
`/api/tenants/demobank/accounts`, but the implemented Accounts endpoint is
`POST /api/accounts` and derives tenant identity from the validated token. The
script and presenter notes were corrected before execution; the corrected
request passed.

Only `01-open-account` was run. No EOD/month-end, as-of, failure/recovery,
role-denial, cross-bank, service-job, or CritterWatch UI walkthrough was run.
This evidence does not establish those behaviors or validate every walkthrough.
