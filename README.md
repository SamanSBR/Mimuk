# Mimuk

Mimuk is a mobile-first, multilingual marketplace foundation built as a modular monolith on .NET 10 and Blazor Web App. Phase 1 focuses on the fixed-price listing and simulated payment path, with administrative controls and CMS content included in the product architecture.

## Local development

Requirements: .NET 10 SDK and Docker Compose.

```sh
docker compose up -d db
dotnet restore Mimuk.slnx
dotnet run --project src/Mimuk.Web
```

The app listens on the URL printed by `dotnet run`. Set `ConnectionStrings__Mimuk` to override the local PostgreSQL connection. Payments are simulated and no real money is processed. No default administrator or development passwords are seeded; create and assign accounts through a controlled local bootstrap process before enabling administrative use.

## Architecture

See [docs/architecture.md](docs/architecture.md) for module boundaries, decisions, and risks. There is one deployable application and one database. Domain modules own their rules and expose application services; cross-module workflows are coordinated in application services. PostgreSQL and ASP.NET Core Identity are the intended persistence and authentication providers.

## Current scope

The first implementation slice establishes the project structure, architecture decisions, and persistence dependencies. Features are added in reviewable parts, each with a local commit. The acceptance workflow, identity setup, responsive UI, and business-rule tests are tracked as implementation work rather than claimed as complete here.
