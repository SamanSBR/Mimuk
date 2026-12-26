# Mission 2C — Order lifecycle

## Transition matrix

| Current state | Trigger and guard | Result |
| --- | --- | --- |
| No order | Authenticated non-owner, available fixed-price listing, new attempt ID | Created with persisted total, currency, seller and UTC deadline |
| Created | Buyer confirms before deadline, listing still eligible and terms unchanged, provider confirms in time | AwaitingDelivery, payment Confirmed, listing Sold |
| Created | Simulated provider declines before deadline | Created, failed attempt recorded, new key allows retry |
| Created | Buyer cancels before deadline | Cancelled |
| Created | Deadline reached or passed | Expired |
| Created | Listing changes, becomes unavailable or another purchase wins before deadline | Invalidated |
| AwaitingDelivery | Existing delivery domain rule marks delivered | Delivered |
| Delivered | Existing undisputed acceptance rule succeeds | Completed |
| Cancelled, Expired, Invalidated, Completed | No outgoing transitions | Terminal |

All other transitions are rejected. Repeated owner cancellation of Cancelled succeeds without a change. Replaying a checkout ID returns its original buyer/listing order without resetting the deadline. A payment key replays its recorded result only for the same order. A confirmed payment also satisfies a new confirmation key. Paid orders cannot be cancelled.

The existing domain makes the seller eligible for payout at Completed. Checkout therefore ends in AwaitingDelivery. This preserves that boundary and adds no delivery or payout actions. An unpaid order does not reserve stock. The buyer reviews the server's saved price before confirming, including when a listing changed since discovery.

## Transaction design

- PostgreSQL serializes order attempts, then listings, then payment keys. The listing lock matches ListingService namespace 3. Checkout holds the listing row and shares locks on seller and category rows. It rereads the owned order after waiting. Each checkout operation uses its own EF change tracker so rolled-back writes cannot leak into a later circuit save.
- Creation and payment check publication, positive fixed price, seller approval, self-purchase, active category and previous confirmed orders. Payment also compares the seller, total and currency. Some prior demo rows paired confirmed purchases with published listings. Discovery and checkout exclude them, and new seeds mark those items sold.
- Listing edits and management close open orders within the listing transaction. Even an identical price after review or a released reservation requires a new attempt. A winning checkout closes competitors in the same transaction as the sale, payment and financial event. A set-based update avoids acquiring competing buyers' advisory locks in reverse order.
- The server checks its injected clock before the simulated call and again when confirmation returns. Confirmation at the deadline is too late. Expiration takes precedence over invalidation for already-due competitors. Rejected stale attempts persist their closed state without recording payment.
- History computes effective expiration on detached rows. Opening details, replaying creation, payment, cancellation or listing activity can persist expiration. No cleanup worker is required. Idle database rows may still read Created, so reports must consider the deadline. Open tabs learn about other buyers' changes on refresh or action. The countdown is advisory.

## Upgrade and compatibility

Stop writers, back up the target database and apply `dotnet ef database update --project src/Mimuk.Web` before restarting. Migration `20261226161338_OrderLifecycle` appends Expired (5) and Invalidated (6) without renumbering existing states. It backfills the required PostgreSQL timestamp with time zone from creation plus 15 minutes. Paid and cancelled records retain their states. Legacy unpaid Created orders are expired if due and otherwise invalidated because their intervening listing history cannot be proven. Buyers must start fresh. Downgrading maps unpaid open, expired and invalidated attempts to Cancelled before dropping the deadline. This loses the reason and cannot restore prior checkout eligibility.

The configured lifetime is 15 minutes by default. `Orders__ExpirationMinutes` accepts 1 through 525600 whole minutes and affects only new orders. Use synchronized host clocks. All supported listing changes must continue through the locked services. Direct database changes that reverse themselves between checks bypass application invalidation. The simulated provider has no external side effects. These transactions do not establish safe real gateway behavior.

## Acceptance checklist

| Check | Result and evidence |
| --- | --- |
| Release and regression | PASS. Baseline 543293d passed 28/28. Final Release build had zero warnings and errors. PostgreSQL enabled, 39/39 passed, zero skipped. Local TRX in `tests/Mimuk.Tests/TestResults/mission2c-final.trx`. EF reported no pending model changes. |
| Ownership, duplicates, cancellation race | PASS. [Lifecycle tests](../tests/Mimuk.Tests/OrderLifecycleTests.cs) cover unauthorized details, payment and cancellation, parallel cancellation, paid cancellation, cancellation versus confirmation and confirmation replay. |
| Expiry | PASS. Tests cover a fresh host with changed configuration, the exact deadline, a late provider response, and confirmation just before expiry. |
| Competing buyers and rollback | PASS. [Concurrency tests](../tests/Mimuk.Tests/CheckoutConcurrencyTests.cs) cover separate circuits, duplicate keys and different keys, listing races, provider failure, failed database save, restored competitor and same-service retry. |
| Listing changes | PASS. Tests cover changed price and currency, category deactivation, seller suspension, reservation and release, same-price edit and reapproval, archive and historical sold listings. |
| Migration | PASS. Previous-schema upgrade, downgrade, repeatable migration and additive demo seed tested on PostgreSQL. |
| Chromium | PASS. [Order workflows](../output/playwright/mission-2c/workflow.txt) include history, keep/cancel, private details, real countdown with one-minute test configuration, reload, stale competing tab and duplicate confirmation. [Listing lifecycle](../output/playwright/mission-2c/lifecycle/workflow.txt) also passed. |
| Responsive checks | PASS. [16 order layouts](../output/playwright/mission-2c/orders.json) and [64 lifecycle layouts](../output/playwright/mission-2c/lifecycle/matrix.json) at 360, 390, 768 and 1440 px, LTR/RTL and light/dark, no horizontal overflow. [Mobile RTL dark](../output/playwright/mission-2c/360-rtl-dark.png) and [desktop LTR light](../output/playwright/mission-2c/1440-ltr-light.png). Chromium emulation only. |
| Persistence after final browser run | PASS. In the isolated development database, three paid orders had three payments and three events. One cancelled, one expired and one invalidated order had zero payments and events. |
| Git | PASS. Working and staged diff whitespace checks. Local commit only. |

See [browser instructions](../tests/browser/README.md) for reproduction. The 64 additional lifecycle screenshots were kept locally under `output/playwright/mission-2c/artifacts`. The repository includes their measurements and the order screenshots.
