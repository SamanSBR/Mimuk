# Mission 3C–3F acceptance

Local implementation `89e0a1c20d290381c29231d4312d976987a1b777` on top of `76f67bff9c58991d5220ac2d735c64bb126dc1be`. No deployment, external delivery channels or payment-provider changes.

## Combined acceptance checklist

- [x] **Discover and contact.** The buyer opened a search result, favorited it, signed in again in a new browser context, followed the saved listing to its public shop, checked the approved picture and sent a listing-specific message. The seller opened it via a live alert. After purchase the saved entry exposed no unavailable listing details and could be removed.
- [x] **Save and resume.** The buyer saved applied text, condition, currency, min/max, photos, recency and sort, renamed the search, closed the browser context, signed in again, reopened the identical query and deleted it. Category slugs use the same URL builder. Reopening starts at page one. Repeated saves preserve custom names.
- [x] **Create and moderate.** An approved seller tested blank-title validation, saved a title and category, reloaded, uploaded a private photo, resumed the draft and previewed a Persian-digit price of 42.75 EUR. An administrator rejected the listing. The seller opened the rejection, corrected the description and resubmitted. Listing and photo approvals were separate. Older drafts are accessible through Show more.
- [x] **Complete and review.** For the same listing, the buyer confirmed simulated payment, the seller recorded delivery, the buyer accepted and posted a five-star review. The seller followed the review notification to the shop. The server verifies buyer, original seller, delivery, acceptance, confirmed payment and matching financial event. The order lock and review primary key prevent duplicate submissions. Tests cover premature, self, concurrent, out-of-range and missing-evidence cases.
- [x] **Notifications.** A second browser observed live rejection, message and order updates. Single-read and all-read controls cleared unread state. The separate dispute workflow followed seller and buyer alerts to the correct order and completed the refund simulation. PostgreSQL tests check private history, retry suppression and dispute recipients.

## Evidence and reproduction

[Browser gallery](../output/playwright/mission-3cf/index.html) · [Measurements](../output/playwright/mission-3cf/matrix.json) · [Browser log](../output/playwright/mission-3cf/browser.txt) · [Regression results by test](../output/playwright/mission-3cf/regression.txt)

Release build had zero warnings and errors. The full .NET suite with PostgreSQL enabled passed 80/80, zero skipped, exit 0. EF reported no pending model changes. Run the README release commands with a dedicated test database. The test runner used `--logger "trx;LogFileName=mission.trx"` and the checked-in report extracts names and outcomes from TRX.

For a new local acceptance database follow the README migration and demo seed instructions. Use separate media storage. Migration `20261226201537_Community` adds four tables, an optional shop photo reference and event triggers. Use EF migrations, including on fresh databases. Startup does not apply schema changes. The local checks used isolated databases, leaving the default database untouched.

With the local host running and the browser dependencies installed per [browser instructions](../tests/browser/README.md), run from the repository root.

```sh
MIMUK_BROWSER_URL=http://127.0.0.1:5296 node tests/browser/mission-3cf.cjs
```

This creates synthetic records, changes the demo shop picture and marks demo seller alerts read. Use a disposable database. The connected run used independent Chromium sessions. The layout matrix measured six routes at 360, 390, 768 and 1440 CSS pixels in English LTR and Persian RTL, both themes. All 96 checks passed with no page overflow, clipped measured buttons or page exceptions. Saved and search matrix views are post-purchase. The populated saved view and preview are separate captures. System fallback fonts were used for the combined run. Physical devices, native pickers and mobile keyboards remain unverified.

Existing browser checks also passed for media access, gallery, replacement, moderation lifecycle, expiry and competing checkout, delivery, dispute/refund, messaging with reconnect, and discovery. Older scripts ran in a temporary copy to preserve previous screenshot collections, with external font loading suppressed for several runs. Keep the 3B fixture isolated from checkout tests. A repeat on the shared database correctly returned 37 instead of 38 after checkout bought fixture 001. The fresh fixture passed all 3B checks. Rapid media-admin reloads exposed a disposed circuit context. A per-load context fixed this and the final media runs produced no server errors.

## Scope and limitations

- Public shops use the approved store name, description and shop creation date. Sellers choose a currently public, approved photo they own, with an initial fallback. There is no independent portrait upload. Contact requires an active listing. Reviews expose stars, text and date without account identifiers.
- A draft needs a title and active category. Photos require a saved listing. Saving is explicit. Editing a published listing still sends it through moderation. No new payment or media delivery path was added.
- Notification history starts at migration. Unique source inserts and actual status transitions gate delivery, including bulk invalidation. The trigger constants follow the persisted marketplace enums. Changes to those values require a migration. PostgreSQL LISTEN/NOTIFY wakes the existing Blazor circuit bus after commit. A listener outage can delay badges until refresh. Opening a chat and marking a notification read are independent actions. Refund and dispute resolution are separate events. Alerts target participants, not an administrator queue.
- The demo dataset is small. Seller lists and favorites load the full matching set, and notification history expands in batches of 30. Large-account performance remains unmeasured.

## Mission 3G priorities

1. **High — navigation and task continuity.** The seller page combines creation, inventory and fulfillment. A seller can see two preview controls while continuing a draft. Evaluate separate task views and retaining scroll position after saving. Make the active order filter obvious on notification landings.
2. **High — explain alerts.** Repeated events with the same short identifier are hard to distinguish. Test safe item labels, grouping by order, and clearer treatment of overlapping chat and bell unread counts.
3. **Medium — photos and drafts.** Saving, opening Manage photos, selecting, uploading and continuing are distinct steps. Test an integrated photo step and clearer upload completion before submission. Keep private previews and independent approval.
4. **Medium — localization and terminology.** Older order, media and account copy still mixes English with Persian. Align shop versus seller, review versus moderation, and delivery versus acceptance. Check mixed-direction timestamps and price punctuation with Persian speakers.
5. **Medium — responsive consistency.** Mobile header icons compete with unread counts, the seller shortcuts wrap and card action heights vary with text length. Compare touch targets and catalog density on real devices before changing the layout.
