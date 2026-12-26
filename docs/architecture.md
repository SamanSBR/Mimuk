# Mimuk architecture decisions

## Context

Mimuk needs a trustworthy multi-seller marketplace with a centrally controlled payment lifecycle, administrator-managed content, and room for auctions and offers later. Phase 1 uses fixed-price purchases and a simulated provider only. Real payment credentials and funds are out of scope.

## Decisions

1. **Modular monolith.** One ASP.NET Core / Blazor Web App hosts Identity, Marketplace, Sellers, Catalog, Listings, Orders, Payments, CMS, Administration, Audit, and Notifications. Module code is grouped by business capability; modules call application interfaces and do not create separately deployed services.
2. **One PostgreSQL database.** EF Core provides transactional persistence. Tables use module-oriented names and explicit relationships. Cross-module order creation and payment confirmation must use transactional application services. External provider callbacks must be idempotent.
3. **Server owns financial facts.** Prices, totals, fees, and future commission values are calculated from persisted data on the server. An order, payment, delivery, dispute, and payout have independent states. State changes are validated transitions and produce append-only financial/audit events.
4. **Provider-independent payments.** An `IPaymentProvider` boundary separates the order workflow from a simulated provider. A payment request has an idempotency key and a persisted result. The demo provider must be visibly labeled as simulated and must never collect or hold money.
5. **Structured CMS.** Content is represented by typed, versioned blocks with validated properties and draft/published state. Rendering uses application components and encoded text; administrators cannot supply executable scripts.
6. **Identity and authorization.** ASP.NET Core Identity authenticates users. Roles and resource ownership are checked on the server for every write. UI visibility is only a convenience. Local setup must not ship a shared administrator password.
7. **Localization and direction.** User-facing strings and content have locale-aware structure. Layout direction is selected from the active culture, with both LTR and RTL covered by UI verification.
8. **Low operational cost.** Local infrastructure is PostgreSQL in Docker Compose. The app remains one process and requires no message broker or external payment service for local development.

## Module map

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
- Media storage is initially a local-friendly abstraction; production storage, scanning, and retention need a deployment decision.

## Phase 1 verification target

Administrator creates a category, seller submits a fixed-price listing, administrator approves it, buyer places and simulates payment for an order, and all three dashboards show the same persisted order. An administrator publishes a homepage banner through CMS and the homepage reads published content without a rebuild. Business-rule tests cover ownership, authorization, valid transitions, and duplicate payment confirmation.

## Implementation notes

- PostgreSQL is configured with EF Core. Development startup creates the initial schema with `EnsureCreated`; this is intentionally a local convenience and is not a production schema migration strategy.
- The application has service-level checks for seller ownership, administrator-only moderation and CMS writes, buyer-only payment, server-side price snapshots, one payment record per order, and unique payment idempotency keys.
- The simulated provider confirms immediately. The local browser experience labels this clearly and does not process funds.
- The browser pages currently use Persian/English locale selection and direction, and structured homepage banners. Full resource-based translation, physical-device review, and complete admin modules remain work items.
- Payment confirmation is protected by unique database indexes and an existing-payment lookup. A production external provider still needs callback authentication, transaction/outbox handling, reconciliation, and robust concurrent retry recovery.
