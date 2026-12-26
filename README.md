# Mimuk

Mimuk is a mobile-first, multilingual marketplace foundation built as a modular monolith on .NET 10 and Blazor Web App. Phase 1 focuses on the fixed-price listing and simulated payment path, with administrative controls and CMS content included in the product architecture.

## Local development

Requirements: .NET 10 SDK and Docker Compose.

```sh
docker compose up -d db
dotnet restore Mimuk.slnx
MIMUK_ADMIN_EMAIL=admin@mimuk.local MIMUK_ADMIN_PASSWORD='Use-a-local-password-12!' dotnet run --project src/Mimuk.Web
```

The app listens on the URL printed by `dotnet run`. Set `ConnectionStrings__Mimuk` to override the local PostgreSQL connection. The administrator is created only in Development when both `MIMUK_ADMIN_EMAIL` and `MIMUK_ADMIN_PASSWORD` are set; use a private local password that meets Identity’s complexity rules. The example command registers `admin@mimuk.local`. Register buyer and seller test accounts through `/Identity/Account/Register`. Apply as a seller, approve the profile in Admin Studio, then submit and approve a fixed-price listing. Payments are simulated and no real money is processed.

## Architecture

See [docs/architecture.md](docs/architecture.md) for module boundaries, decisions, and risks. There is one deployable application and one database. Domain modules own their rules and expose application services; cross-module workflows are coordinated in application services. PostgreSQL and ASP.NET Core Identity are the intended persistence and authentication providers.

## Phase 1 status

Implemented: ASP.NET Core Identity, category creation, seller application and approval, fixed-price listing submission and approval, public search, buyer checkout, customer orders, simulated payment records, and editable multilingual homepage banners. A published banner is read from PostgreSQL on each homepage request. Release build and automated business-rule tests are part of local verification.

Current limitations: development startup uses EF Core `EnsureCreated`; production migrations and deployment bootstrap are not provided yet. There is no real payment provider, shipment tracking integration, seller payout, dispute workflow, media library, auction engine, negotiated offers, or email delivery. Browser/device acceptance could not run in this workspace when Docker and browser runtimes were unavailable; the data-backed acceptance path still needs a local run against PostgreSQL.
