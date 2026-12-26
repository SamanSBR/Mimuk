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
