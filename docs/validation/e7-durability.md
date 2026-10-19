# E7-S2 durability validation contract

## HTTP idempotency

`POST /api/accounts` and `POST /api/tenants/{tenantId}/accounts` accept an optional `Idempotency-Key` header (1–128 printable ASCII characters). The key is scoped to the authenticated tenant. A successful first request returns the existing `201 Created` response and stores only a SHA-256 digest of the key alongside the canonical request digest and original account ID in the same tenant database transaction as the account stream/outbox. For keyed opens, the account UUID is deterministically derived from tenant ID plus key, so concurrent first requests contend on the same event-stream ID rather than creating two accounts. Repeating the same key and semantic body returns the original `201` body and `Location` without creating another account. Reusing a key with a different body returns `409 Conflict` without mutation. Missing keys preserve existing non-idempotent behavior; malformed keys return `400 Bad Request`.

Tenant scope comes from the validated authentication pipeline, never from the key or an untrusted request field. The raw key is not stored or logged. The only user identifier propagated is the explicit `actor_id` value derived from the validated subject; bearer tokens, full principals, other claims, and roles are excluded from idempotency data, message headers, envelopes, logs, and event payloads.

## Messaging durability and retry

Accounts and Finance use balanced Wolverine durability, transaction application, Marten/Wolverine integration, and startup resource/schema setup. Rabbit listeners explicitly use durable inboxes and publishers durable outboxes; native RabbitMQ DLX is disabled transport-wide and on each listener. `AllowDurableEndpoints` explicitly permits CritterWatch on the same durable service queues; blanket durability policies are avoided so internal/system endpoints are not accidentally made durable. Wolverine therefore persists exhausted failures in its PostgreSQL-backed `wolverine_dead_letters` table. `NpgsqlException`, `TimeoutException`, and Marten's `ConcurrentUpdateException` wrapper for PostgreSQL serialization conflicts receive three bounded cooldown retries (50ms, 200ms, 500ms), then move to Wolverine's error storage. Unknown/rejected tenant exceptions move there immediately; E1's mapper continues to quarantine invalid tenant envelopes before tenant inbox selection. Existing Finance E1 ingress quarantine remains intact.

Finance's stable source-event key is `AccountOpened.AccountId` (also the account stream ID); Accounts emits it as the `source_event_id` audit header. It is independent of Rabbit delivery/envelope IDs. Finance checks the existing journal stream before writing, so retries or dead-letter replay cannot create a second journal. Wolverine dead-letter replay is available through `IMessageStore.DeadLetters.ReplayAsync(...)` / `MarkDeadLetterEnvelopesAsReplayableAsync(...)`, the JasperFx `storage replay` command when command parsing is enabled, or SQL (`UPDATE wolverine_dead_letters SET replayable = true WHERE id = @id`). This sample does not expose a public replay endpoint or enable the optional JasperFx CLI parser; the integration test uses the exact-message SQL replay flag and the running durability agent. Native broker DLX remains deliberately disabled.

## Audit metadata

Wolverine username relay is enabled in both services and carries only the authenticated identity name. Accounts creates outgoing audit headers from validated identity/tenant data using the allowlist `actor`, `actor_id`, `issuer`, `tenant_id`, `publisher`, plus stable `source_event_id`; `actor_role` is not propagated. Wolverine's incoming-message propagation policy is restricted to `actor`, `actor_id`, `issuer`, `tenant_id`, and `publisher`. Correlation and causation use envelope/Marten metadata. Consumers revalidate tenant and publisher; propagated audit data is not authorization proof.

## Validation seam

No public fault-injection or replay endpoint is added. Integration tests install a test-only `mt_events` trigger scoped to a synthetic account stream that raises PostgreSQL serialization failure SQLSTATE `40001`, and count attempts with a sequence (which survives transaction rollback). After bounded retries, tests inspect the exact dead-letter row, drop the trigger, and execute `UPDATE wolverine_dead_letters SET replayable = true WHERE id = @id`; Wolverine's durability agent requeues that same envelope ID. The test then asserts one journal after replay and after a fresh-envelope duplicate. E1's Development-only malformed-tenant mapper/quarantine remains separate and unchanged.

## Automated validation

- `dotnet build CoreBanking.slnx --no-restore`: 0 warnings, 0 errors.
- `PATH="/opt/podman/bin:$PATH" ASPIRE_CONTAINER_RUNTIME=podman dotnet test tests/CoreBanking.Tests`: two consecutive cold runs, each 55 passed, 0 failed, 0 skipped.
- `podman ps -a` was empty before, between, and after those runs.
