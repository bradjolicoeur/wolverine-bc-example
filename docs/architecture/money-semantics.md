# Money semantics

Account postings use .NET `decimal` values serialized as JSON numbers. Supported
account currencies are USD, CAD, and EUR, all with two minor-unit decimal
places in this example. Posting amounts must be positive and exactly representable
to two decimal places; the API rejects excess precision rather than rounding it.
No binary floating-point values or implicit currency conversions are used.

Each account has one currency. Deposits, withdrawals, and hold operations must
name that currency, and the account stream rejects a mismatch. Withdrawals and
new holds are limited by the current balance less active holds. Product interest
calculation rounding remains governed by the immutable product terms and is
separate from transaction-posting validation.

## Recorded time and business time

`GET /api/accounts/{accountId}/balance?asOfTimestamp=...` replays the account's
immutable event stream using Marten's persisted event `Timestamp`, inclusive of
events whose recorded timestamp is at or before the requested
ISO-8601 timestamp (which must include `Z` or a numeric UTC offset). The
response reports the requested event-time boundary, the last included
`Timestamp`, and the included event's global sequence as `EventWatermark`.
`Timestamp` is when Marten recorded the event; it is not the event's `OccurredAt`
or `PostedAt`, and neither is the business-effective `BusinessDate`. The last
included event's occurrence time and business date are returned separately for
context; neither controls recorded-time replay.

Events append in transaction order. A late-arriving posting is recorded at its
actual append time, even when its `OccurredAt` or `BusinessDate` is earlier; it
therefore appears only in recorded-time queries whose boundary includes its
Marten `Timestamp`. This example does not provide a business-date replay API or
backdate Marten event timestamps. Corrections are additional compensating
postings/events with their own recorded timestamp and business date. Existing
events are never edited or deleted, and a correction does not rewrite the
historical result at a boundary preceding that correction. This slice defines
that policy but does not add a dedicated correction endpoint; compensating
postings use the ordinary posting flow until a separately authorized correction
workflow is designed.

## Accruals, closed periods, and statement corrections

Accrual schedules take their bank business date and stable run key from the
scheduler occurrence in the configured bank time zone, not from the time a
delayed message is handled. A completed accrual date is immutable: a late
account input is recorded once with its original business date and source
metadata, but does not rewrite, reopen, or recalculate that completed batch.
The late fact may affect later as-of accrual calculations; this example does
not automatically route it into the next open period or reject a legitimate
delivered fact.

Finance likewise records a delivered late source fact with its original
business date and actual posting time. It does not change an accounting
period's close event or its event/projection watermarks, and it cannot alter a
statement revision already issued from an earlier snapshot. After Finance
projections include the later fact, an authorized, reason-coded statement
reissue is required to capture a fresh snapshot and watermarks. The old
revision remains unchanged; only the new revision can show the late fact when
its business date is within that statement period.

Statements are captured revisions, not a parameterized `asOfTimestamp` API.
Issuance selects Finance-owned journal facts for the account/product/version at
the captured journal sequence watermark, then includes deposit-liability lines
whose business date lies within the inclusive period boundaries (with their
sign reversed for the customer statement). The period-close watermark is not
the issuance cutoff: a reissue can include a later-recorded journal with an
earlier business date. This is distinct from recorded-time account replay
above. Statement GET freshness measures the statement projection against the
latest statement-revision event; the separate trial-balance projection gate
prevents issuance/reissue while journal processing is behind. A stopped
statement projection can therefore return a stale older revision even after
the new revision was durably issued. See the [two-tenant lag/recovery
evidence](../validation/e6-finance-recovery.md).

Accruals and Finance use the injectable .NET `TimeProvider` for domain
operation timestamps, with the system clock as the service default. This clock
does not control scheduler occurrence identity or Marten's persisted event
`Timestamp`; Marten continues to assign its recorded timestamp during
persistence.

## Account lifecycle

Freeze is allowed from Open or Dormant; unfreeze is allowed only from Frozen.
Dormancy is marked only from Open and reactivation only from Dormant. Closure is
allowed from Open, Frozen, or Dormant only after the current balance is zero and
all holds have been released. Every transition appends a reason-coded domain
event; history and prior postings remain unchanged. Lifecycle endpoints require
a teller identity and an `Idempotency-Key`.
