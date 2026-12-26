# Mission 2F.2 — Financial recovery and failure simulation

## Architecture assessment

Payments and refunds both persist a PostgreSQL intent before contacting the local simulator. Each intent has one stable provider idempotency key and immutable requested amount and currency. Provider state is stored separately from PostgreSQL, so a database rollback after simulator success leaves a recoverable provider record. Confirmation, order transitions, financial events and audit outcomes commit together under the per-order PostgreSQL advisory lock. Unique indexes enforce one payment and one refund operation per order, one confirmation/refund/payout event per order and one settlement outcome. A confirmed refund preserves the original confirmed payment row and removes payout eligibility.

Payment reconciliation reads provider state and uses the order-locked finalizer. Refund reconciliation follows the same pattern. Both recheck durable status while holding the order lock before querying the provider, then finalize under the order lock; a worker that loses the race sees the terminal row and cannot add another financial effect. Unknown provider state is not resubmitted. Unknown, mismatched and late successful operations remain visible for administrative review. The simulator’s file-backed state survives application process restart and uses atomic replacement plus a local named mutex, but it does not fsync data/directories, provide replicated durability, or coordinate hosts reliably. It is local test infrastructure, not a payment provider.

## Failure and recovery matrix

| Failure | Provider state | Application policy |
|---|---|---|
| Explicit rejection | Rejected | Persist failed payment/refund; payment may be retried with a new buyer request key, refund requires administrator review/dismissal policy. |
| Timeout before processing | Unknown | Do not blindly retry; preserve intent and require provider status evidence or manual review. |
| Timeout after success | Confirmed in simulator | Persist unknown intent, then query the same stable key and finalize exactly once. |
| Temporary provider unavailability | Unchanged/unknown | Persist unknown and retry status lookup later; never create a new operation key. |
| Delayed confirmation | Pending then confirmed | Keep order blocked while pending; repeated reconciliation observes confirmation. |
| Duplicate confirmation | Same stable-key record | Idempotent provider lookup and locked finalizer; unique event constraints prevent duplicate effects. |
| Database failure after provider success | Confirmed in simulator, DB transaction rolled back | Reconcile persisted intent using same key after DB recovery. |
| Process termination during payment | Depends on checkpoint | Intent-before-provider survives; provider-success-before-DB-write is recovered from file state after restart. |
| Refund success with lost response | Confirmed in refund file | Reconcile the original refund key and atomically persist order/event/dispute changes. |
| Amount, currency, order or payment reference mismatch | Confirmed but inconsistent | Preserve provider snapshot and intent, set manual-review state, block settlement. |
| Payment reconciliation vs cancellation/expiry | Serialized by order lock | If cancellation/expiry wins before provider success, late success becomes NeedsReview; no automatic fulfillment or payout. |
| Two buyers / another order during uncertainty | Intent is Pending/Unknown | Keep listing unavailable until an authoritative result; no second charge attempt. |
| Refund reconciliation vs dispute resolution | Serialized by order lock | Confirmed refund is terminal; dismissal cannot override unresolved or confirmed refund. |
| Concurrent workers/admin retries | Stable operation plus order lock | One financial transition; subsequent worker records an already-finalized observation or no-op. |

Failure injection comes only from simulator modes and is rejected outside Development or Testing when configured through environment variables. There is no HTTP or administrator control that can select arbitrary failure behavior.

## Process termination evidence

The PostgreSQL test launches `tests/Mimuk.CrashChild` as a separate process against a disposable test schema. The child commits a payment intent, invokes the simulator and writes a checkpoint only after the provider success file is persisted. The parent observes that checkpoint and calls `Process.Kill(entireProcessTree: true)`, without graceful shutdown. It asserts the child exited abnormally and the PostgreSQL intent remained Pending. A fresh service/provider instance then reconciles from PostgreSQL and the simulator file: one payment confirmation and one financial event, followed by a zero-effect repeat reconciliation. The test passed in the full 68-test run.

## Verification

Baseline at `e6e7e8781e51bcde57c1eb4799484eefb4ebeb4c`: 64/64 PostgreSQL-backed tests passed. Final: 68/68 passed, including genuine process termination, unknown payment/refund no-resubmit, delayed refund, and concurrent reconciliation coverage. Release builds for the solution and crash child passed with zero warnings/errors; `git diff --check` and both browser JavaScript syntax checks passed. Fresh disposable PostgreSQL databases applied all 11 migrations through `20261226182358_RefundOrderInvariant`; `dotnet ef migrations list` showed the same history. No new migration was needed.

Browser acceptance on the final disposable database completed purchase, dispute, seller response, administrator refund, buyer/seller history, pending and failed admin operations visibility, role boundaries and 48 responsive layout checks. Its order ID and screenshots are in `output/playwright/mission-2f2-final/`. `tests/browser/mission-2f2-audit.sql` directly compared PostgreSQL with the isolated simulator state file: one keyed confirmed payment and one keyed confirmed refund, both with matching IDs/references, amount 42.75 EUR and currency EUR; zero missing events, duplicate charges, duplicate refunds, duplicate financial events, refunded payout eligibility or active-dispute payout eligibility. The simulator files each contained exactly one corresponding operation.

The demo seeder also supplies 70 historical confirmed and 15 pending payment rows with empty provider idempotency keys, plus 15 failed rows. They are intentionally non-provider demo history. The administrator panel surfaces pending/failed rows and identifies the missing provider key as a manual-review discrepancy. The reconciliation audit query separates those rows from keyed live provider operations.

## Remaining production limitations

- No real gateway adapter, authenticated callbacks, provider status-query semantics, provider guarantees or secret management.
- Simulator JSON files do not provide fsync, backup/restore coordination or multi-host consistency.
- Provider timeout-before-processing remains ambiguous because a real provider’s authoritative lookup is absent; the safe action is manual review, not retry.
- Manual refund or chargeback execution is not implemented. A late successful payment after expiry/cancellation must be handled outside automatic fulfillment.
- Operational alerting, retention, access review, support runbooks and reconciliation ownership are outside this local-only mission.

## Mission 2G recommendations

1. Select one real provider and document its idempotency lifetime, lookup behavior, callback authentication and refund semantics before implementing an adapter.
2. Introduce a durable inbox/outbox or provider event ledger with verified callback replay handling, then test duplicate, stale and out-of-order events.
3. Define manual-review actions and two-person controls for mismatches, late charges, chargebacks and refund failures; retain immutable history.
4. Specify payout release separately, with an explicit settlement provider and no direct disbursement until reconciliation and access controls are reviewed.
5. Add production-grade secret storage, alerts, retention, backups and multi-instance coordination before any deployment.
