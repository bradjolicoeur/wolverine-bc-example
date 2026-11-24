# E10-S2 CritterWatch navigation

**Validated:** 2026-10-31, 14:36:36–14:44 EDT

**Result:** Verified the local CritterWatch UI navigation and read-only views against a validation-owned AppHost. No operator actions or business HTTP requests were issued. This confirms the navigation paths and the fresh runtime's empty-state displays; it does not prove that the UI displayed events from the separate walkthrough runs.

**Upgraded-stack follow-up (E14, 2026-11-03):** a controlled EOD run now has
exact Error/`DevelopmentDemoFaultException` and Ok hops for the same envelope
through the keyless `GET /api/critterwatch/conversations/{conversationId}`
surface. The native Conversations When view compacted it to `handled` with
a retry glyph, and summary `hasFailure=false` did not reflect the historical
Error hop. Use individual hop status/description, not that summary flag.
The completed error hop appeared after the retry cooldown, not immediately
at injection; Messaging Explorer metrics stayed blank. See
[E14 evidence and limitations](e14-visible-recovery-demo.md#critterwatch-observation-and-limitations)
for the actual response screenshot, exact correlation and presenter steps.

## Runtime and data provenance

Before startup, ports `18080–18087` had no listeners, the AppHost process was
absent, and the Podman container and volume inventories were empty. The
documented Podman environment and default launch profile were used:

```sh
export PATH="/opt/podman/bin:$PATH"
export ASPIRE_CONTAINER_RUNTIME=podman
dotnet run --project src/CoreBanking.AppHost
```

The CritterWatch console was reachable at `http://localhost:18083`. Accounts,
Finance, CritterWatch, Party, Products and Accruals `/health` endpoints, plus
the DemoBank Keycloak discovery document, returned HTTP 200 before UI inspection.
The CritterWatch browser page was opened directly on the local console; no
private browser tabs or external operator pages were used.

This was a fresh, validation-owned AppHost with session-lifetime stores, not a
reset of pre-existing data. No synthetic HTTP workflow was created during this
navigation run. No token, password, license key, connection string, or
authorization header was read or recorded. No screenshots were saved.

## Verified navigation and observations

### Services and message stores

1. Open **Services** from the left navigation and select
   **CoreBanking.Finance.Service**.
2. The service overview showed `Healthy`, communication URI
   `rabbitmq://queue/finance`, static-multiple tenancy, two tenants, two
   projections, one document store, 13 message types, 35 endpoints, two
   brokers and three message stores. On current builds, the **Health checks**
   card should show **Registered**, with the `wolverine` check tagged `ready`.
   The existing Aspire `/health` endpoint includes Wolverine runtime readiness;
   `/alive` still checks process liveness only. These endpoints are enabled in
   Development.
3. Open the **Durability** tab. Its **Message Stores** table listed:

   | URI | Role | Incoming | Outgoing | Scheduled | Handled | Dead Letter |
   | --- | --- | ---: | ---: | ---: | ---: | ---: |
   | `finance-master/public` | Main | 0 | 0 | 0 | 2 | 0 |
   | `finance-demobank/public` | Tenant | 0 | 0 | 0 | 0 | 0 |
   | `finance-harborcu/public` | Tenant | 0 | 0 | 0 | 0 | 0 |

4. Open **Tenants**. The page described static tenancy as configured at
   startup and read-only at runtime. It mapped `demobank` and `harborcu` to
   PostgreSQL databases with the corresponding names; both rows were marked
   **Read-only**.

### Handler and routing diagnostics

1. Open **Messaging Explorer**. The **Messages** table displayed message types,
   handler/destination, and per-hour execution, effective-time, DLQ and
   exception metrics. At this snapshot 60 of 61 rows reported no metrics.
2. Open **Endpoints** to inspect broker endpoint direction and status. Finance
   showed `rabbitmq://exchange/finance.events` as a sending exchange;
   `finance.account-opened`, `finance.account-transactions`, and
   `finance.accruals` queues as listening endpoints; and `finance.eod` as a
   sending queue.
3. Open **Routing**, locate the `EndOfDayRunRequested` row for
   `CoreBanking.Finance.Service`, and select **Explain**. The explanation showed
   `ExplicitRouting` as a terminating source and
   `rabbitmq://queue/finance.eod` as the final route. Local and conventional
   routing were skipped because the explicit rule had already matched. This
   is a routing explanation, not a live broker-consumer health check.

### Event streams, projections, and documents

1. Open **Event Store Explorer**. On the **Operations** tab, choose
   `demobank` in the tenant selector. The Finance store showed high-water mark
   `0` and “no events appended yet”; two async projections were `Idle`, with
   no projection activity and zero projection dead letters.
2. Select **TrialBalanceReadModel** in the projection table. Its detail page
   (`/projections/CoreBanking.Finance.Service/TrialBalanceReadModel:All`)
   showed a multi-stream async projection on `Marten.DocumentStore`, shard
   `TrialBalanceReadModel:All`, current sequence `0`, high-water mark `0`,
   progress `0%`, and Idle state. Pause, Restart and Rebuild controls were
   visible but were not used.
3. Return to **Event Store Explorer** and select **Streams**. The page showed
   stream-type/version/id filters and “Showing 0 of 0 loaded streams” /
   “No streams to display”.
4. Select **Event Explorer**. The read surface offered **By Stream**, **By Tag
   (DCB)** and **By Metadata**; without a stream id, **Load Events** remained
   disabled and the page asked for a stream id or a stream's View events
   action.
5. Open **Document Store Explorer**, choose `demobank`, then **Configuration**.
   The store was `marten://main`; configuration showed the public schema,
   `CreateOrUpdate`, and six document mappings. On the **Documents** tab,
   document-type selection was disabled in this fresh view, so document
   queries were not performed.

### Read-only message status

Open **Dead Letters**. The active service scope was
`CoreBanking.Finance.Service`; after the summary loaded it said
“No dead letter queue entries found.” Replay and discard controls were
disabled with no selection. No replay, discard, pause, restart, rebuild,
eject, tenant, metrics-delete or other operator action was attempted.

The dashboard also showed five total services, five healthy, zero active
alerts, and zero DLQ total. These are point-in-time console observations, not
proof that a business workflow completed or that every underlying RabbitMQ
listener has been queried.

## Limits

- The stores created for this run were fresh and empty of business event
  streams. Consequently, the stream and projection pages verified navigation
  and empty-state behavior only. The first-account, EOD, recorded-time/recovery,
  authorization, and month-end business results are documented separately in
  their individual E10 walkthrough reports; this console session did not
  inspect those other runs' stores.
- The UI showed actionable controls, but none were invoked. This report does
  not verify licensed actions, license status, browser authorization-code/PKCE,
  the full token-negative matrix, raw Marten authorization headers, or
  in-flight restart recovery.
- A zero DLQ count or an Idle projection on this fresh run must not be used to
  infer the state of a prior workflow or an unrelated service.

## Cleanup

The tracked AppHost command was stopped after capture. Aspire removed its
session-lifetime containers. The exact DCP helpers spawned at 14:36 were
stopped by PID after the AppHost stopped. Final checks at 14:44 EDT found no
AppHost/DCP process, listener on ports `18080–18087`, Podman container, or
Podman volume. No pre-existing data was reset and no volume was manually
deleted.
