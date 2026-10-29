# Safe demo reruns and local reset

This guide is for the synthetic, local Aspire environment only. The AppHost
defines disposable development resources, not production services. A reset
destroys local demo state; it is not required for most reruns.

## Prefer a logical rerun

Keep existing evidence and use fresh identifiers where a walkthrough supports
them:

- In [the account walkthrough](01-open-account.md), choose a new `DEMO_RUN_ID`.
  Its Party, product, and account idempotency keys then create a new logical
  example instead of replaying the previous one. Use the resulting new account
  for later steps.
- For the [recorded-time deposit](03-as-of-and-recovery.md), use a fresh
  `DEMO_AS_OF_DEPOSIT_KEY` and a new account. Reuse the same key and body only
  to recover an uncertain client request; a changed body with that key is not
  a new run.
- The [daily accrual walkthrough](02-end-of-day.md) deliberately derives a
  stable run key from tenant, business date, and calculation version. An
  identical key replays the logical run; do not invent a different key to
  force another posting. Inspect existing evidence first, or use a date whose
  run has not already completed and whose prerequisites are ready.
- Finance's EOD POST creates a new audit job each time. Poll its returned
  `jobId`; do not repeat the POST to check completion.

These are different idempotency boundaries. A new account `DEMO_RUN_ID` does
not make the fixed-date accrual key or Finance EOD POST idempotent.

## Optional destructive local reset

Before any reset, preserve or back up synthetic evidence you want to keep. A
clean AppHost stop/start discards local database and event-store contents,
Keycloak realm data, and local broker state. That includes tenant databases
and the disposable local IdP; it does not affect production.

The current AppHost source (`src/CoreBanking.AppHost/Program.cs`) declares
container resources named `postgres`, `rabbitmq`, and `keycloak`. PostgreSQL
holds tenant stores such as `accounts-demobank`, `finance-harborcu`,
`party-demobank`, `products-demobank`, and `accruals-demobank`, as well as the
context `*-master` stores and `critterwatch`. Keycloak imports the local
`demobank` and `harborcu` realm exports. Aspire's current composition requests
no durable data volumes; the README documents these containers as
session-lifetime. Realm import skips a realm that already exists, so editing an
export alone does not update a running/persisted realm.
These are Aspire resource names, not fixed container IDs: runtime IDs are
instance-specific and must be obtained and verified from the AppHost/runtime
you own, not copied from documentation.

1. Confirm this is the AppHost instance you own. If a shared AppHost is active,
   do not stop or reset it. Stop your own AppHost normally with Ctrl+C; a clean
   stop lets Aspire dispose of its session-lifetime containers. Starting that
   AppHost again creates fresh disposable stores and imports the realm exports.
2. If the AppHost was terminated forcibly and left containers behind, use
   `podman ps -a` (or the Docker equivalent) only to inventory candidates.
   Verify each exact container ID against the AppHost instance/project identity
   and expected Aspire resource name (`postgres`, `rabbitmq`, or `keycloak`)
   before removing it. Remove only a verified exact ID, one at a time. Inspect
   one exact ID at a time; if ownership or identity is uncertain, stop and ask
   the AppHost owner. The README's
   [reset-and-cleanup notes](../../README.md#reset-and-cleanup) describe the
   specific-container procedure.
3. Do not remove a container merely because its name or image looks familiar.
   Inspect its mounts first. Stopping or removing a container does **not**
   destroy a separately persisted named volume. This AppHost does not request
   such volumes; if inspection finds one, do not delete it as part of this
   guide. A volume requires its own confirmed demo ownership, backup decision,
   and explicit operator approval.

There is deliberately no one-shot reset script or generic volume/container
cleanup command here. Never use `docker system prune`, `podman system prune`,
`compose down -v`, broad container globs, or generic volume deletion. Do not
target unrelated or shared services.

**No reset was performed for this change, and no runtime validation occurred.**
