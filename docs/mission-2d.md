# Mission 2D — Delivery, acceptance and settlement integrity

## State transitions

| Source | Authorized action | Result | Seller payout | Financial event |
| --- | --- | --- | --- | --- |
| Created and payable | Buyer confirms simulated payment | AwaitingDelivery / AwaitingSeller | NotEligible | SimulatedPaymentConfirmed |
| AwaitingDelivery / AwaitingSeller | Seller confirms delivery | Delivered / Delivered | NotEligible | None |
| Delivered / Delivered | Buyer explicitly accepts | Completed / Accepted | Eligible | SellerPayoutEligible |
| Delivered or Completed | Authorized repeat delivery | Unchanged | Unchanged | None |
| Completed | Authorized repeat acceptance | Unchanged | Unchanged | None |
| Created, Cancelled, Expired or Invalidated | Attempt either delivery action | Rejected | Unchanged | None |

The [pre-payment rules](mission-2c.md) still apply. The checkout deadline stops governing the order once payment succeeds. A paid order never completes on a timer. An open dispute, an existing hold or an inconsistent payment blocks advancement. Eligibility has no disbursement side effect.

## Authorization

| Principal | Record delivery | Accept delivery | History |
| --- | --- | --- | --- |
| Approved seller owning the order's seller profile | Yes, after payment | No | Own seller orders |
| Order buyer | No | Yes, after delivery | Own buyer orders and details |
| Other account, including a new owner of the listing | No | No | No access through buyer or seller ownership |
| Administrator role alone | No | No | Existing admin overview |
| Anonymous user | No | No | Sign-in required |

The authenticated actor comes from IActorContext. Seller approval follows the existing seller dashboard policy. Seller identity uses the order's recorded SellerId and the associated profile's UserId. A buyer cannot act as their own seller. Authorization runs before retry handling. The acting user ID and server UTC instant are recorded separately for each action.

## Architecture and corrected defects

- MarketplaceOrder already implemented the two transitions. They lacked authorized service commands, durable actor and time fields, and a financial record of eligibility. The domain now owns these updates and restricts writes to DeliveryStatus and PayoutStatus. MarketplaceService coordinates persistence using the existing per-order PostgreSQL advisory lock, operation-local EF context and transaction.
- Seller history previously followed the listing's current seller. History and commands now use the seller on the original purchase. The sold listing's current availability, price and currency do not govern delivery.
- A confirmed status alone cannot prove the original amount. Delivery and acceptance require one confirmed payment matching the order and its payment-confirmation event. Acceptance stores the payment ID, amount and currency on the eligibility event in the same commit as the order change. A filtered unique index permits one event of each protected type per order. A replay preserves the first actor, timestamps and event IDs.
- Payment and eligibility events describe different milestones for the same amount. Summing both as sales would double-count revenue. The existing dashboard uses confirmed payments. No settlement transfer, commission, refund, dispute processing, carrier or external provider was added.
- The seller can filter, confirm or back out, and refresh orders. Buyers see progress and a separate irreversible confirmation describing the consequence of acceptance. Both see completed order history and the original price.

## Upgrade and legacy orders

Back up the target database, stop writers and run `dotnet ef database update --project src/Mimuk.Web`. Migration `20261226162550_DeliveryAcceptance` adds four nullable audit columns and the unique financial event index. No historical actors, dates or eligibility events are inferred. Duplicate protected event types for one order will block index creation. Investigate such records before upgrading and preserve the original ledger.

Existing completed orders retain eligibility without a new grant. A previously delivered order can be accepted by its buyer if the original payment and confirmation reconcile. Missing historical delivery details remain unknown. Downgrading drops the audit columns and index, so preserve a backup. Fresh demo fixtures create the audit and event rows together. Reseeding leaves existing records alone.

## Verification

- Release build passed with zero warnings and errors. The full suite with PostgreSQL enabled went from 39/39 at f635287 to 52/52, zero skipped. EF reported no pending model changes. Local result file is `tests/Mimuk.Tests/TestResults/mission2d-final.trx`.
- [13 PostgreSQL cases](../tests/Mimuk.Tests/DeliveryAcceptanceTests.cs) exercise ownership and listing reassignment, denied acceptance, premature acceptance, concurrent and duplicate delivery, six competing acceptance requests, late retries, historical amounts, delivery rollback, eligibility rollback, database uniqueness, inconsistent payments, closed attempts, held or disputed orders and legacy migration. Both injected failures were retried through the same service.
- [Chromium workflows](../output/playwright/mission-2d/workflow.txt) and [64 responsive measurements](../output/playwright/mission-2d/matrix.json) cover seller delivery, buyer confirmation and both completed views at 360, 390, 768 and 1440 px, LTR/RTL, light/dark. [Seller confirmation](../output/playwright/mission-2d/seller-360-rtl-dark.png), [buyer confirmation](../output/playwright/mission-2d/buyer-360-ltr-light.png), [seller history](../output/playwright/mission-2d/completed-1440-ltr-light.png) and [buyer receipt](../output/playwright/mission-2d/receipt-360-rtl-dark.png).
- The previous order and listing workflows ran against the same disposable database with separate output paths. The order expiry run used a one-minute host. The extra 80 layout checks and the 64 new checks found no horizontal overflow. These are browser measurements, not physical-device tests.
- [Direct PostgreSQL results](../output/playwright/mission-2d/postgres.txt) from the [read-only audit](../tests/browser/mission-2d-audit.sql) reconcile the final browser order with one 42.75 EUR payment, one matching payment event and one matching eligibility event. The actor checks pass and eligibility time equals acceptance time. Both inconsistency counts are zero across the fresh database.
- [Reproduction instructions](../tests/browser/README.md#mission-2d). Git whitespace checks passed. No deployment or push.

## Remaining limits

Recording delivery is a seller assertion. The buyer remains responsible for confirming receipt. A seller who loses approval cannot record delivery through this workflow. There is no automatic resolution for missing actors, inconsistent historical records or an inactive buyer. A future payout system needs its own authorization, disbursement records and reconciliation. The local index protects against duplicate event types, while eligibility and actor checks depend on using the application service for writes.
