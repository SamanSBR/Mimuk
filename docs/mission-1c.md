# Mission 1C verification

Run on 26 December 2026, starting from `7f37aa4`. Application revision `ba4d421`, browser driver `a706ce9`. Local .NET 10.0.405 SDK, EF Core 10.0.16, PostgreSQL 17 in Compose, Playwright 1.65.2 with headless Chromium. All transactions used the simulated provider.

## Database evolution

Development previously called EnsureCreated on startup. Migrations now run explicitly. [Setup and upgrade instructions](../README.md) include a backup, a one-time adoption command for a matching development schema and a separate demo command.

| Check | Observed result |
| --- | --- |
| Empty database | EF created the schema and recorded only `20261226104111_Baseline`. The automated clean migration check found zero accounts. |
| Existing database | Restored a full dump of `mimuk_final` to a new `mimuk_1c_adoption` database. Compared the schema and adopted the copy. The original databases were left in place. |
| Preservation | 500 listings and 200 orders remained. SHA-256 of the data dump excluding EF history and randomized pg_dump restrict lines was `d5bde0420631120cf10f509de7cf90bfeee07618185b77c08810529c69acb633` both before and after. The integration test also followed a child category to its original parent. |
| Drift and repeat execution | A renamed column blocked adoption with no history entry. Re-adoption of a migrated schema was refused. Repeating database update applied nothing. EF detected no pending model changes. |
| Seeding twice | 121 users, 62 categories, 20 shops, 500 listings, 200 orders, 100 payment records, 70 financial events and 5 banners. The owner's changed listing title, admin role and password still worked. |
| Production isolation | Local launches with Production and an explicit connection rejected the seed flags and separately refused the seeded database. The production Identity validator rejected the short demo password. |

The probe compares PostgreSQL columns, indexes and constraints in the current schema. It does not certify arbitrary custom triggers, permissions, views or data quality. Rehearse on a copy if a database has local customizations.

## Regression suite

Release build succeeded with 0 warnings and 0 errors. All 18 xUnit tests passed with 0 skipped, including five PostgreSQL tests. The PostgreSQL suite ran with `MIMUK_TEST_POSTGRES` configured and removed its temporary schemas. [Run commands](../README.md#release-regression-suite).

Coverage includes seller applications, administrator checks, inactive sellers, unpublished listings, self-purchase, order ownership, cancelled orders, disputes, retries after provider failure, cross-order key reuse, migrations and demo isolation. Two simultaneous contexts reused one checkout attempt and returned one confirmed payment and one financial event. One context had tracked a price of 28.00 before another changed the stored price to 34.75. Both orders returned the persisted 34.75 total.

## Browser verification matrix

[Reproduce the run](../tests/browser/README.md) · [Screenshot gallery](../output/playwright/mission-1c/index.html) · [Machine-readable matrix](../output/playwright/mission-1c/matrix.json)

| Interaction | Result |
| --- | --- |
| Administrator, seller, buyer | Passed. Signed in independently with the three Identity forms and demo credentials. |
| Category and submission | Passed. Added Studio pottery my4b2vea and selected it in the seller form. Guest search returned no matches while the listing awaited review. |
| Administrative approval and discovery | Passed. Approved the matching row and found the new item through header search. |
| Checkout | Passed. Double-clicked Buy on Glazed stoneware bowl · my4b2vea. The confirmation appeared and the purchase button became disabled. |
| Paid order visibility | Passed. One matching row in buyer orders, seller dashboard and admin recent orders. Each showed 42.75 EUR, confirmed payment, awaiting delivery and awaiting seller. |
| Banner | Passed. Published “Handmade finds for your home” through the admin editor and read it on the guest homepage. |
| Mobile search, theme and language | Passed. At 360 px search opened with focus and closed with Escape. Dark mode survived reload and switching to RTL retained the listing URL. Switched back to light and LTR. |
| Access controls | Passed. Buyer and seller received access denied at /admin. The seller's buyer history excluded this sale. A buyer saw the seller application without submission tools. Guest checkout required login. |
| Logout | Passed. Each role signed out via POST. Direct visits to orders, seller tools and administration respectively required sign-in again. |

PostgreSQL linked listing `811a8218-229a-4223-b724-2c663ef04cab` to order `3f170f65-cf6c-4cc3-9bde-14b3d3dd2fac`, simulated reference `SIM-6341c8100895` and one matching event. All three amounts were 42.75 EUR. Repeated verification runs left three separately named purchases in the isolated evidence database.

The original home navigation timed out at 3.5 seconds and succeeded when theme.js was blocked. A MutationObserver was repeatedly replacing the button text it observed. An idempotent update fixed navigation with the script enabled. Rapid navigation also exposed disposed database contexts. Public reads now use scopes that last until the query completes. The final browser run exited successfully with no server warnings or failures.

## Visual coverage

Each of 15 views has 16 full-page captures, covering 360×800, 390×844, 768×1024 and 1440×900, both themes, and both English LTR and Persian RTL. All 240 passed document and selected element width checks. Representative images were reviewed visually. The workflow ran once per acceptance run, with a separate visual sweep across all combinations.

- Guest views include home, search, login, registration and password recovery.
- Buyer views include listing detail, orders, seller application and access denied.
- Seller views include the dashboard, missing route and error page. The error page was opened directly.
- Administrator views include the studio, account management and sign-out page.

Repairs included missing mobile navigation, overlaid hero artwork, sign-in visibility, cramped tables, low-contrast text, misdirected admin anchors, language switching, missing Identity script sections and default sign-out and reconnect content.

## Remaining defects and limits

- Persian mode still contains English text and English fallback banners. The visual pass covers browser viewports, without physical devices, other browser engines or a full accessibility audit.
- Reopening a listing starts a new checkout attempt. The app has no inventory reservation or single-item sell-through guarantee. A retry in one visit is protected, but a fresh purchase is a separate action.
- A seller profile determines selling eligibility. Approving a profile does not synchronize the Identity Seller role. Keep profile checks authoritative until that policy is resolved.
- Search is case-sensitive, returns at most 24 results and matches a category by its exact slug. The home category row lists only eight parents. Admin recent orders shows 20 orders.
- The banner editor opens the latest English record. Switching locale changes that record's locale instead of loading an independent revision. Editing and publishing are not versioned.

## Missing functionality

Email delivery and usable password recovery, product photography, structured specifications, full CMS pages, a cart, fulfillment tools, disputes, payouts, provider callbacks and real settlement remain outside the current workflow. Account settings and recovery were checked for rendering only. See the [architecture review and Phase 2A plan](architecture.md#mission-1c-review).
