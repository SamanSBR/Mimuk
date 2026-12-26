# Mimuk

Mimuk is a mobile-first, multilingual marketplace foundation built as a modular monolith on .NET 10 and Blazor Web App. The current product supports fixed-price listings, seller review, simulated checkout, order tracking, category management, and editable homepage banners.

## Local development and database upgrades

**Existing development database from 7f37aa4 or earlier** — follow the adoption instructions below before running the update command.

Requirements: .NET 10 SDK and Docker Compose.

```sh
docker compose up -d db
dotnet restore Mimuk.slnx
dotnet tool restore
# For a NEW database or one already under EF migrations
dotnet ef database update --project src/Mimuk.Web
# Generate demo data once (repeatable and additive):
dotnet run --project src/Mimuk.Web -- --seed-demo-data --confirm-demo-seed
# Run the app:
dotnet run --project src/Mimuk.Web
```

The seed command requires the Development environment and the explicit `--confirm-demo-seed` flag. It only adds missing records with stable IDs; it does not delete or overwrite existing records. No reset command is provided. Set `ConnectionStrings__Mimuk` to point at a separate local development database if you want to keep demo content isolated. Startup and seeding require an up-to-date schema. Neither runs migrations.

Demo accounts are created only by the explicit seed command in Development. Passwords are stored with ASP.NET Core Identity hashing:

| Role | Email | Password |
| --- | --- | --- |
| Administrator | `admin@market.test` | `admin` |
| Seller | `seller@market.test` | `seller` |
| Buyer | `buyer@market.test` | `buyer` |

Development Identity accepts passwords of four or more characters without character-class rules. Production retains the 12-character policy and does not run the seed command. The admin panel is at `/admin`. The seller account has an approved sample shop; other seller states appear among the remaining demo accounts.

The generator creates 20 seller profiles, 100 buyer accounts, 12 parent and 50 child categories, 500 listings, 200 orders, 100 simulated payment records, and 5 homepage banners. It generates only states supported by the current domain. CMS pages, media library, cart, shipping, seller payouts, and real payments are not implemented. Cards show an illustration until a listing has approved media.

### Adopt an existing EnsureCreated database once

Stop writers and back up the selected database first. These examples target the default Compose database. Change both database names together for a different development instance. Restore the tools as above.

```sh
export ConnectionStrings__Mimuk='Host=localhost;Database=mimuk;Username=mimuk;Password=local-dev-only'
docker compose exec -T db pg_dump -U mimuk -Fc mimuk > "$HOME/mimuk-before-adoption-$(date +%s).dump"
dotnet run --project src/Mimuk.Web -- --adopt-baseline
dotnet ef database update --project src/Mimuk.Web
dotnet ef migrations list --project src/Mimuk.Web
```

Check the backup succeeded before adoption. The Development command compares columns, constraints and indexes in the current schema to a temporary copy of the baseline in a transaction. It requires permission to create a schema. A match records only the baseline in EF history. If the schema differs, inspect the reported object against `dotnet ef migrations script 0 Baseline --project src/Mimuk.Web` and reconcile the difference before retrying. Never drop tables or insert history manually to bypass the check. For existing migration history, use the normal update command.

For future changes, run `dotnet ef migrations add ChangeName --project src/Mimuk.Web -o Infrastructure/Migrations`, review the generated changes and SQL, then apply the update. Keep schema upgrades separate from demo seeding. Use a separate production database and reviewed migration scripts with backups.

## Verification

See [Mission 3C–3F](docs/mission-3cf.md) for saved items, public shops and reviews, listing previews, notifications, migration requirements and browser evidence.

See [Mission 3A listing conversations](docs/mission-3a.md) for messaging policies, migration notes, and browser evidence.

See [Mission 2D delivery and settlement integrity](docs/mission-2d.md), the [Mission 2C order lifecycle and verification](docs/mission-2c.md), [Mission 1C results](docs/mission-1c.md), [browser run instructions](tests/browser/README.md), and [screenshot gallery](output/playwright/mission-1c/index.html).

## Architecture

See [docs/architecture.md](docs/architecture.md) for module boundaries, decisions, and risks. There is one deployable application and one database. Domain modules own their rules and expose application services; cross-module workflows are coordinated in application services. PostgreSQL and ASP.NET Core Identity are the intended persistence and authentication providers.

## Existing functionality and limitations

Implemented routes are `/`, `/search`, `/listing/{guid}`, `/sell`, `/admin`, `/account/orders`, `/account/orders/{guid}`, and ASP.NET Core Identity account routes under `/Identity/Account/*`. Admin tools for categories, listing and seller reviews, recent orders, and homepage banner editing are sections of `/admin`. Search supports bilingual ranked discovery, URL-based filters, suggestions, and pagination. See [Mission 3B search and discovery](docs/mission-3b.md). Checkout opens a buyer-only review page. A buyer can confirm simulated payment or cancel before the UTC deadline. Set `Orders__ExpirationMinutes` to change the 15-minute default for new orders.

After simulated payment the seller can record delivery on `/sell`. The buyer confirms receipt in order details. Acceptance completes the order and grants seller payout eligibility. No funds are transferred. See [the upgrade notes](docs/mission-2d.md#upgrade-and-legacy-orders) before upgrading an existing database.

Buyers can dispute paid orders awaiting delivery or acceptance. Sellers can respond and administrators can dismiss a dispute or approve a full simulated refund. Refunds use the durable payment-operation and reconciliation boundary; an order is marked refunded only after provider confirmation. Refunds preserve the original payment and block payout eligibility. See [Mission 2E recovery notes](docs/mission-2e-recovery.md).

There is no cart, address management, customer profile editor, payment history page, media library, email delivery, shipment tracking, or seller payout integration. Auctions and negotiated offers are modeled as enum values but are not available in the workflow. Production deployment and administrator provisioning remain operator tasks.

Outside Development the host requires an explicit connection string and refuses a database containing the deterministic demo account IDs. Demo seeding also refuses to assign roles to unrelated accounts using demo email addresses.

## Release regression suite

The PostgreSQL tests create and remove uniquely named test schemas in a dedicated database. Without `MIMUK_TEST_POSTGRES` these tests are skipped.

```sh
# Once, on the local Compose instance
docker compose exec -T db createdb -U mimuk mimuk_tests
export MIMUK_TEST_POSTGRES='Host=localhost;Database=mimuk_tests;Username=mimuk;Password=local-dev-only'
dotnet build Mimuk.slnx -c Release
dotnet test Mimuk.slnx -c Release --no-build
```

## Media development status

See [Mission 2A status](docs/mission-2a.md). Media processing requires `ffmpeg` and `ffprobe`. Private variants default to `src/Mimuk.Web/App_Data/media`, or set `Media__Root` to an absolute location. Apply migrations with `dotnet ef database update --project src/Mimuk.Web` before startup.
