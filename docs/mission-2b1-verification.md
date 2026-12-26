# Mission 2B.1 verification and hardening

## Acceptance checklist

| Area | Result | Evidence |
| --- | --- | --- |
| Lifecycle transitions and invalid domain transitions | PASS | `MarketplaceDomainTests.Listing_lifecycle_allows_only_the_defined_transitions` |
| Seller ownership, admin review permission, rejection, edit and resubmission | PASS | Workflow tests and browser run |
| Home, search, direct route visibility | PASS | Browser run before/after reserve, sale and archive |
| Public media revoked when listing leaves Published | PASS | PostgreSQL media workflow checks all four public variants while Reserved |
| Two independent buyers race to pay one listing | PASS | PostgreSQL test: exactly one confirmed payment; loser stays Created and has no payment row |
| Duplicate confirmation and failed-payment retry | PASS | Existing workflow and parallel circuit PostgreSQL coverage; failed payment leaves listing Published, successful retry marks it Sold |
| Concurrent reservation and archival against checkout | PASS | PostgreSQL independent-session race test |
| Provider failure and database write rollback | PASS | PostgreSQL test verifies order, listing and payment rows remain unchanged |
| Seller, administrator and buyer browser workflows | PASS | [workflow evidence](../output/playwright/mission-2b1/workflow.txt) |
| Responsive layouts at 360, 390, 768 and 1440 px, LTR/RTL, light/dark | PASS | [64 captures and measurements](../output/playwright/mission-2b1/matrix.json); zero horizontal overflow |
| Full PostgreSQL-backed regression suite | PASS | 28 passed, 0 failed, 0 skipped |
| Release build and `git diff --check` | PASS | Release build: zero warnings/errors; diff check clean |

## State transition matrix

| Current state | Allowed next states | Rejected transitions |
| --- | --- | --- |
| Draft | PendingReview, Archived | Published, Rejected, Reserved, Sold |
| PendingReview | Published, Rejected, Archived | Draft, Reserved, Sold |
| Published | PendingReview (detail edit), Reserved, Sold, Archived | Draft, Rejected |
| Rejected | PendingReview (resubmit), Archived | Published, Reserved, Sold |
| Reserved | Published, Sold, Archived | PendingReview, Rejected, Draft |
| Sold | none | all transitions |
| Archived | none | all transitions |
| Unpublished (legacy) | none | all transitions |

Administrators can approve or reject only PendingReview listings. Rejection requires a nonblank reason. Sellers can mutate only listings they own while their seller profile is approved. Every seller mutation and admin review uses the same PostgreSQL per-listing advisory lock as checkout.

## Defects found and corrected

- Seller reserve/archive did not share checkout's listing lock. Concurrent payment and seller state changes could overwrite each other. Seller lifecycle mutations and admin review now take the same lock, reload state after acquiring it, and save in a transaction.
- The seller listing UI reused a Blazor key for sibling elements, crashing `/sell` when listing cards rendered. The duplicate key was removed.
- Adding rejection input with `InputText` bound to a dictionary index caused Blazor field-expression evaluation to throw on `/admin`. It now uses a native bound input, and the admin can reject with a required reason.
- Browser review caught these rendering defects before acceptance; both role workflows now complete.

## Test counts and results

Mission 2A.2 documented 23 existing tests. Mission 2B.1 adds five independently counted tests: lifecycle domain transitions, service boundary ownership/permissions, distinct-buyer PostgreSQL checkout race, concurrent reserve/archive versus checkout, and provider/database failure consistency. Final result: **28 passed, 0 failed, 0 skipped**.

The checkout race uses independent PostgreSQL DbContext sessions. Exactly one payment record and one AwaitingDelivery order remain; the losing order remains Created with no payment. A database constraint failure during payment save rolls back both the listing Sold transition and order confirmation.

## Remaining risks

- Reserved listings have no expiry or cancellation workflow and remain reserved until the seller releases, sells, or archives them.
- The current provider is simulated. A future real payment integration must use provider-side idempotency and reconciliation because a confirmed external charge cannot be atomically rolled back with PostgreSQL if the database commit fails.
- Advisory locking protects application service paths. Direct database writes that bypass these services are outside this guarantee.

No deployment or remote push was performed. The result is ready for local review and commit.
