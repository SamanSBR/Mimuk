# Chromium acceptance run

Use a separate local Development database with the seeded accounts. Each run creates a category, listing, paid simulated order and financial event and changes the English homepage banner. The screenshot option replaces the evidence images and JSON in `output/playwright/mission-1c`. Keep unrelated data out of this database.

With Docker Compose up and the local EF tool restored, start the application from the repository root in one terminal.

```sh
export ConnectionStrings__Mimuk='Host=localhost;Database=mimuk_acceptance;Username=mimuk;Password=local-dev-only'
dotnet ef database update --project src/Mimuk.Web
dotnet run --project src/Mimuk.Web -c Release -- --seed-demo-data --confirm-demo-seed
dotnet run --project src/Mimuk.Web -c Release -- --urls http://localhost:5297
```

In another terminal, with Node.js 20+ available, run the following from the repository root.

```sh
cd tests/browser
npm ci
npx playwright install chromium
MIMUK_BROWSER_URL=http://localhost:5297 npm run verify -- --screenshots
```

Omit `-- --screenshots` for the workflow alone. The driver uses independent browser contexts, the actual Identity forms and interactive Blazor controls. It checks for page exceptions, console errors other than 404 responses, unexpected routes and measured overflow. Review server logs separately for circuit errors and inspect the gallery for readability and overlapping content.

## Mission 2C

Use the disposable seeded database above. Run the normal verification workflow and
`node mission-2b1-lifecycle.cjs` with the default lifetime. The lifecycle driver
replaces its Mission 2B.1 captures, so use a separate output directory to preserve previous evidence.

For the countdown and stale-tab workflow, start the Development host with
`Orders__ExpirationMinutes=1` and run the following from this directory.

```sh
MIMUK_BROWSER_URL=http://localhost:5297 node mission-2c-orders.cjs
```

Allow the one-minute countdown to finish. This test cancels an order, expires another,
then uses a second account to buy the same listing while the first buyer's page is open.
It saves measurements and representative screenshots in `output/playwright/mission-2c`.

## Mission 2D

On a fresh, migrated, seeded Development database, run the normal host with the
default checkout lifetime. From this directory use
`MIMUK_BROWSER_URL=http://localhost:5297 npm run verify -- --delivery`.
This extends the existing purchase flow with seller confirmation, explicit buyer
acceptance, history checks and 64 layout measurements. It updates evidence in
`output/playwright/mission-2d`. The order ID is printed after the dashboard checks.

From the repository root, verify that order and the seeded database with the
read-only audit. Replace the database and order ID with the disposable run's values.

```sh
docker compose exec -T db psql -X -A -v ON_ERROR_STOP=1 -U mimuk -d mimuk_acceptance \
  -v order_id="$ORDER_ID" < tests/browser/mission-2d-audit.sql
```

Expect a single completed order with both actor matches, two events pointing to
the same confirmed payment, and both inconsistency counts at zero. The audit
expects fresh synthetic records with complete delivery history.
