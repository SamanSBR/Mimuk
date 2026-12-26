# Mimuk

Mimuk is a mobile-first, multilingual marketplace foundation built as a modular monolith on .NET 10 and Blazor Web App. The current product supports fixed-price listings, seller review, simulated checkout, order tracking, category management, and editable homepage banners.

## Local development

Requirements: .NET 10 SDK and Docker Compose.

```sh
docker compose up -d db
dotnet restore Mimuk.slnx
# Generate demo data once (repeatable and additive):
dotnet run --project src/Mimuk.Web -- --seed-demo-data --confirm-demo-seed
# Run the app:
dotnet run --project src/Mimuk.Web
```

The seed command requires the Development environment and the explicit `--confirm-demo-seed` flag. It only adds missing records with stable IDs; it does not delete or overwrite existing records. No reset command is provided. Set `ConnectionStrings__Mimuk` to point at a separate local development database if you want to keep demo content isolated. The application uses EF Core `EnsureCreated` locally.

Demo accounts are created only by the explicit seed command in Development. Passwords are stored with ASP.NET Core Identity hashing:

| Role | Email | Password |
| --- | --- | --- |
| Administrator | `admin@market.test` | `admin` |
| Seller | `seller@market.test` | `seller` |
| Buyer | `buyer@market.test` | `buyer` |

Development Identity accepts passwords of four or more characters without character-class rules. Production retains the 12-character policy and does not run the seed command. The admin panel is at `/admin`. The seller account has an approved sample shop; other seller states appear among the remaining demo accounts.

The generator creates 20 seller profiles, 100 buyer accounts, 12 parent and 50 child categories, 500 listings, 200 orders, 100 simulated payment records, and 5 homepage banners. It generates only states supported by the current domain. CMS pages, media library, cart, shipping, seller payouts, and real payments are not implemented. Listing photography is not supported by the current listing/media model; cards show an explicit no-photo illustration state rather than a broken external image.

## Architecture

See [docs/architecture.md](docs/architecture.md) for module boundaries, decisions, and risks. There is one deployable application and one database. Domain modules own their rules and expose application services; cross-module workflows are coordinated in application services. PostgreSQL and ASP.NET Core Identity are the intended persistence and authentication providers.

## Existing functionality and limitations

Implemented routes are `/`, `/search`, `/listing/{guid}`, `/sell`, `/admin`, `/account/orders`, and ASP.NET Core Identity account routes under `/Identity/Account/*`. Admin tools for categories, listing and seller reviews, recent orders, and homepage banner editing are sections of `/admin`. Search supports query and category filtering. Checkout creates an order and immediately runs the simulated payment provider.

There is no cart, address management, customer profile editor, seller public profile, per-order details screen, payment history page, media library, email delivery, dispute handling, shipment tracking, or seller payout integration. Auctions and negotiated offers are modeled as enum values but are not available in the workflow. Production migrations and deployment bootstrap are not provided.

Release build and automated business-rule tests run with `dotnet build Mimuk.slnx -c Release` and `dotnet test Mimuk.slnx -c Release`.
