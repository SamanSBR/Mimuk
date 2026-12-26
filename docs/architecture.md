# Mimuk architecture decisions

## Context

Mimuk needs a trustworthy multi-seller marketplace with a centrally controlled payment lifecycle, administrator-managed content, and room for auctions and offers later. Phase 1 uses fixed-price purchases and a simulated provider only. Real payment credentials and funds are out of scope.

## Design targets

1. **Modular monolith.** One ASP.NET Core / Blazor Web App hosts Identity, Marketplace, Sellers, Catalog, Listings, Orders, Payments, CMS, Administration, Audit, and Notifications. Module code is grouped by business capability; modules call application interfaces and do not create separately deployed services.
2. **One PostgreSQL database.** EF Core provides transactional persistence. Tables use module-oriented names and explicit relationships. Cross-module order creation and payment confirmation must use transactional application services. External provider callbacks must be idempotent.
3. **Server owns financial facts.** Prices, totals, fees, and future commission values are calculated from persisted data on the server. An order, payment, delivery, dispute, and payout have independent states. State changes are validated transitions and produce append-only financial/audit events.
4. **Provider-independent payments.** An `IPaymentProvider` boundary separates the order workflow from a simulated provider. A payment request has an idempotency key and a persisted result. The demo provider must be visibly labeled as simulated and must never collect or hold money.
5. **Structured CMS.** Content is represented by typed, versioned blocks with validated properties and draft/published state. Rendering uses application components and encoded text; administrators cannot supply executable scripts.
6. **Identity and authorization.** ASP.NET Core Identity authenticates users. Roles and resource ownership are checked on the server for every write. UI visibility is only a convenience. Local setup must not ship a shared administrator password.
7. **Localization and direction.** User-facing strings and content have locale-aware structure. Layout direction is selected from the active culture, with both LTR and RTL covered by UI verification.
8. **Low operational cost.** Local infrastructure is PostgreSQL in Docker Compose. The app remains one process and requires no message broker or external payment service for local development.

## Intended module map

| Module | Owns |
| --- | --- |
| Identity | Accounts, roles, authentication |
| Catalog | Nested categories and listing conditions |
| Sellers | Seller profiles and approval |
| Listings | Fixed price listing lifecycle and moderation |
| Orders | Buyer purchase and independent order/delivery/dispute states |
| Payments | Provider abstraction, idempotency, payment states and financial events |
| CMS | Localized structured pages, banners, menus, media references and publishing |
| Administration | Admin workflows and dashboard projections |
| Audit / Notifications | Administrative event history and user notices |

## Risks and assumptions

- Simulated payment behavior is suitable only for local demonstrations; settlement, refunds, disputes, fraud controls, and payment reconciliation need a regulated provider and separately reviewed designs.
- Currency, tax, shipping, seller identity verification, and jurisdiction are unspecified. Phase 1 must make the currency explicit and avoid implying tax or shipping compliance.
- A public production launch needs threat modeling, deployment secrets, operational monitoring, backup/restore drills, rate-limit tuning, and accessibility review.
- Auctions and negotiated offers are future listing methods. Their eventual reservation, expiry, and winner-selection rules need separate decisions before implementation.
- Media storage is not implemented yet; production storage, scanning, and retention need a deployment decision.

## Phase 1 verification target

Administrator creates a category, seller submits a fixed-price listing, administrator approves it, buyer places and simulates payment for an order, and all three dashboards show the same persisted order. An administrator publishes a homepage banner through CMS and the homepage reads published content without a rebuild. Business-rule tests cover ownership, authorization, valid transitions, and duplicate payment confirmation.

## Implementation notes

- PostgreSQL is configured with EF Core. Apply versioned migrations explicitly. See the README for adoption of the previous development schema.
- The application has service-level checks for seller ownership, administrator-only moderation and CMS writes, buyer-only payment, server-side price snapshots, multiple attempts with one confirmed payment through the service, and unique payment idempotency keys.
- The simulated provider confirms immediately. The local browser experience labels this clearly and does not process funds.
- The browser pages currently use Persian/English locale selection and direction, and structured homepage banners. Full resource-based translation, physical-device review, and complete admin modules remain work items.
- A unique key index, transaction-scoped PostgreSQL advisory locks on order and payment key, and a confirmation lookup protect the simulated payment path. A production external provider still needs callback authentication, transaction/outbox handling, reconciliation, and robust concurrent retry recovery.

## Mission 1C review

Keep the modular monolith and one database. The immediate constraint is that several pages own persistence queries and share a circuit lifetime with writes. Public storefront reads now have independent scopes. Move remaining reads into typed projections with short-lived contexts, retain server-side commands for writes and keep authorization next to the operation. Treat the module map above as a target. Administration is a single component today, and audit and notifications have no standalone implementation.

| Area | Obstacle in the current repository | Recommended boundary and validation |
| --- | --- | --- |
| Product media | Listing.ImageUrl is optional text. ProductCard and ListingDetails use placeholders. There is no ownership, ordering, moderation or storage lifecycle. | Add asset metadata and ordered listing links, a storage interface and derived thumbnail sizes. Authorize uploads against the seller and keep unapproved originals private. Test ownership, storage failure, cleanup and old listings. |
| Category attributes | CatalogCategory has a parent but no attribute schema. Listing.Condition is free text. | Start with typed, versioned category definitions, units and allowed values. Specify inheritance and how older listings retain valid values. Enforce required fields on the server at submission. |
| Search | MarketplaceService uses Contains, exact slug filtering, full entities and Take(24). No cursor, facets or language normalization. | Extract a published-listing projection and deterministic cursor with an ID tie breaker. Measure PostgreSQL search indexes on representative English and Persian queries before considering another service. Preserve seller and category visibility predicates. |
| Administration | Admin.razor loads metrics and every pending row together. DbContext reads, commands and navigation are coupled. | Split review queues, orders, catalog and CMS into authorized routes with independent pagination and query services. Require the current pending state on write and record reviewer decisions. |
| Dynamic CMS | CmsService updates a single mutable banner. There is no page identity, revision history or independent draft for each language. | Use stable page keys, locale-specific revisions, typed blocks and an atomic published revision pointer. Validate internal actions and media references. Test preview isolation, fallback and rollback. |
| Payments | IPaymentProvider.ConfirmAsync returns a synchronous result. The demo provider runs inside a database transaction. SellerId on orders and the event IDs lack explicit foreign keys. | Before any external provider, audit existing references, add appropriate constraints and model durable attempts. Commit an intent before network I/O. Use a provider event inbox, verified callbacks, reconciliation and a unique confirmation invariant. Never hold the current transaction across a network call. Test duplicate and out-of-order events with a fake provider. |

## Proposed Phase 2A — product media

1. **Agree on lifecycle and limits.** Define supported image types, dimensions, maximum count, seller ownership, cover ordering, review visibility, deletion and retention. Decide how editing published images triggers renewed review.
2. **Add an additive migration.** Introduce assets and ordered listing links with foreign keys and uniqueness constraints. Leave existing listings readable with zero assets. Rehearse on an adopted copy and verify record counts and relationships.
3. **Implement seller intake.** Use a local development storage adapter behind an interface. Validate decoded files, strip metadata, generate variants and record failures. Keep originals private and make abandoned uploads eligible for cleanup.
4. **Connect moderation and presentation.** Preview the submitted set in listing review. Render approved thumbnails and detail images, retaining the current fallback for listings without media. Include alt text, keyboard navigation and RTL ordering.
5. **Gate completion on evidence.** Verify cross-seller access denial, failed uploads, reordering, unpublished visibility, orphan cleanup and migration safety. Repeat the Release suite and the role workflow with and without images, compare page sizes and update the responsive gallery.

Keep category attributes, search expansion, CMS revisioning, admin decomposition and payment provider changes in separate follow-up work.
