# Mission 2E-R: disputes and simulated refunds

## Recovery result

The original Mission 2E commit and artifacts were not recoverable from the current local repository: local and remote-tracking refs only exposed Mission 2D and the partial Mission 2F head; the reflog and linked-worktree list contained no 2E work; there were no stashes or other local Mimuk checkouts; and the only unreachable commit was unrelated older work. Mission 2E was rebuilt on top of `e2a32529c007c6e3b27dcfaee710a5c6bfc11d37`. The untracked `output/playwright/mission-2f/` evidence was preserved.

## State and authorization rules

| Dispute state | Allowed next state | Actor | Order effect |
|---|---|---|---|
| None | Open | Owning buyer | Preserve paid `AwaitingDelivery` or `Delivered` order state; block delivery, acceptance and settlement |
| Open | RefundPending | Administrator | Durable refund intent is persisted before provider call; order remains in its prior state |
| Open | Dismissed | Administrator | Preserve the prior order/delivery state and restore normal processing |
| RefundPending | Refunded | System after matching provider confirmation | Mark order Refunded, record one refund event, preserve original payment |
| RefundPending | NeedsReview | System after explicit provider rejection or mismatch | Keep dispute active and settlement blocked |
| NeedsReview | RefundPending | Administrator retry | Reuse the same provider idempotency key and operation |
| NeedsReview | Dismissed | Administrator only if provider outcome is authoritative failed | Preserve prior order state |

| Action | Authorized actor | Guard |
|---|---|---|
| Open/read own dispute | Buyer who owns order | Paid, uncompleted order in the eligible state; unique active dispute constraint |
| Respond | Order's seller | Active dispute; response recorded as an immutable actor/timestamp message |
| Resolve/refund/dismiss | Administrator | Nonempty reason; order, payment and dispute revalidated under order lock |
| Reconcile | Administrator | Durable operation and stable provider reference; amount/currency/reference must match original payment |

Active-dispute uniqueness is enforced in PostgreSQL. Refund operation uniqueness is enforced per order and provider key. A partial unique financial-event index prevents both refund and payout eligibility for one order. Refund confirmation and the order/event/dispute changes commit atomically. Provider state lives in a separate simulator file, so database rollback does not erase provider success; reconciliation retries use the same key and recover that success. Unknown outcomes stay unresolved and block competing purchase, acceptance and delivery paths.

Dismissal is not completion: it preserves the prior order state and requires the ordinary buyer acceptance step later. A refunded listing remains unavailable and is never republished automatically. Refunds copy the confirmed original payment amount and currency; the payment row remains historical and confirmed.

## Migration and compatibility

`20261226181333_DisputesAndRefunds` adds dispute/message and refund-operation/audit storage, partial active-dispute uniqueness and financial-event uniqueness. `20261226182358_RefundOrderInvariant` constrains refunded order/payment state. Existing orders receive no fabricated disputes or refund operations; prior payment and payout history remains intact. Migrations were applied against a fresh PostgreSQL database for verification.

## Verification record

The known 2F baseline was 55/55 PostgreSQL tests. The rebuilt dispute/refund coverage adds nine PostgreSQL cases; the final Release test run passed 64/64. The Release build passed with zero warnings and errors. A fresh PostgreSQL database applied all migrations through `20261226182358_RefundOrderInvariant`; `dotnet ef migrations list` showed the same applied history. `git diff --check` and both browser JavaScript syntax checks passed.

Playwright completed the purchase, dispute, seller response and administrator refund workflow. It verified buyer and seller history, ineligible payout, and 48 responsive combinations across three roles, LTR/RTL, light/dark and widths 360, 390, 768 and 1440, with no horizontal overflow. Captures and the tested order ID are in `output/playwright/mission-2e/`. The direct PostgreSQL audit for that order found one confirmed 42.75 EUR payment, one matching confirmed refund operation and event, zero payout events, and `expected_refund_invariants = true`. Global refunded-order/payout conflicts and active-dispute/payout eligibility counts were both zero.

Browser verification exposed two form binding defects: dictionary-index bindings on the administrator resolution and seller response `InputTextArea` controls crashed their Blazor circuits when disputes existed. Those controls now use explicit value/input handlers. The admin category action also waits for dashboard initialization to complete before accepting a write.

## Limitations

The simulator stores provider state in local files and uses a local named mutex. It is intended for a single local deployment, not a multi-host production provider. Mission 2F still lacks real-provider authentication, provider-specific idempotency guarantees, authenticated callbacks, external status-query behavior, secret management, alerting and operational recovery procedures. Local filesystem files are not a production durability or multi-host strategy. A real provider and separately reviewed refund/chargeback policies are still required. Actual disbursement remains disabled.
