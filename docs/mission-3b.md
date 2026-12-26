# Mission 3B — Search and product discovery

Mission 3A baseline `1c20aa6f6ffdf248fc3a5f2a6dfb5281f7639019`. The starting working tree was clean.

## Assessment

Mission 3A searched title and description with a case-sensitive substring over the entire input, optionally selected one exact category slug, and returned the newest 24 rows. Its result count reflected those 24 rows. The discovery page had a batch cover query, but no pagination, sort controls, filter history, or suggestions. The listing table had category and seller foreign-key indexes. It had no search, publication, or price indexes.

Listings have title, description, seller-entered condition, fixed price, currency and category. Catalog categories have parent IDs. Listing media has approval and ordering metadata. There is no structured brand, model, seller geography, listing location, or category-specific attribute data. Brand and model strings are searchable wherever sellers entered them into searchable fields. The discovery UI offers filters backed by stored values.

## Search and eligibility

- The discovery service shares the eligibility predicate used by listing details and checkout. It requires a published listing, approved seller, active category, and no confirmed purchase or unresolved payment attempt. Result cards and the photo filter require an approved asset owned by the listing seller. The card selects the approved cover or first approved image in listing order. Public and owner media endpoints retain their existing access checks.
- Discovery uses PostgreSQL 17 and `pg_trgm`. Partial GIN indexes cover normalized title and description for published listings. B-tree indexes cover publication sorting, single-currency prices, and iteration over available condition/currency pairs. Facet candidates still pass the full public eligibility predicate.
- Count and pages are read in one repeatable-read transaction. Each page projects 24 cards and includes the cover ID in the page query. It issues four SELECTs, plus transaction control. Suggestions issue two SELECTs and return at most six titles and four eligible categories. The typing debounce is 225 ms and outdated requests are aborted and ignored. Six recent searches are kept in the current browser and can be cleared.
- Parent filters include descendants. The condition filter uses the stored seller label. Prices use decimal amounts in the selected ISO currency, with EUR as the default for a price bound or price sort. There is no currency conversion. The publication timestamp is set on approval. Historical records with unknown publication dates are excluded from date filters. Newest uses creation time when publication time is unknown. Listing ID breaks ties in all four sorting modes.

## Relevance

Input is normalized with Unicode compatibility normalization, lowercase, whitespace and punctuation folding, and removal of Arabic tatweel. Supported equivalences include Arabic `ي` and `ى` with Persian `ی`, Arabic `ك` with Persian `ک`, and Persian, Arabic-Indic, and Latin digits. The half-space is treated as a word separator. There are no translation or transliteration aliases. For example, `آیفون` and `iPhone` match their respective spellings or a listing that carries both spellings.

Each distinct term must match a title or description substring, an active category name or slug (including an ancestor), or a fuzzy title word. Fuzzy matching uses the PostgreSQL strict word trigram operator on alphabetic terms of at least four characters, with PostgreSQL's default threshold of 0.5. Terms containing digits use literal matching. The relevance sort applies these tiers in order.

1. Exact normalized title.
2. Exact full-query phrase on title word boundaries.
3. Number of literal terms matched. A fully literal match ranks ahead of a partial fuzzy match.
4. Title starts with the query.
5. Per-term score of 8 for a whole title word, 4 for a partial title word, 2 for category, 1 for description, and 0 for fuzzy alone.
6. Publication time or creation-time fallback, followed by listing ID.

| Query | Verified result |
| --- | --- |
| `ThinkPad T14s` | Exact title first. Description-only case match ranks above a typo-only listing. |
| `thinkpad t14` | `Lenovo ThinkPad T14` ranks ahead of `ThinkPad T14s` because `t14` ends at a word boundary. |
| `Thinkpd T14s` | Literal `Thinkpd T14s renewed` first. `ThinkPad T14s` is also returned through typo matching. |
| `لنوو`, `لپ تاپ`, `لپ‌تاپ`, `لپ تاپ لنوو T14s` | `لپ‌تاپ لنوو ThinkPad T14s` |
| `آیفون ۱۳` and `iPhone 13` | `آيفون ١٣` and `iPhone 13`, respectively. |
| `RTX 3060` and `سامسونگ A33` | Both mixed-script and alternate numeral versions resolve to the listing's literal model. |

## Disposable benchmark

The [benchmark source](../tests/benchmarks/discovery.cs) populates 1,000, 10,000, and 100,000 listings in an empty PostgreSQL database whose name begins with `mimuk_discovery_bench_`. Data includes eight categories, 32 sellers, draft listings, suspended sellers, varied prices and conditions, two currencies, and English, Persian, and mixed-script titles. For each operation it runs four warmups and measures 40 sequential observations through EF Core and PostgreSQL on loopback. Times exclude browser, application rendering and debounce. The baseline uses the unchanged 3A browse and cover queries with the discovery indexes transactionally removed. The baseline has no advanced filters or suggestions endpoint.

Run from repository root with `MIMUK_DISCOVERY_BENCHMARK` set to the connection string of a fresh disposable database.

```sh
dotnet run --configuration Release --file tests/benchmarks/discovery.cs -- output/playwright/mission-3b/plans
```

[Raw measurements](../output/playwright/mission-3b/benchmark.csv) and [PostgreSQL EXPLAIN plans](../output/playwright/mission-3b/plans/) include the SQL for search, filters, count, facets, covers and suggestions.

Median / p95 milliseconds.

| Operation | 1,000 | 10,000 | 100,000 | SELECTs |
| --- | ---: | ---: | ---: | ---: |
| 3A search | 5.03 / 9.31 | 9.30 / 10.04 | 94.34 / 118.05 | 2 |
| 3A category search | 8.41 / 10.40 | 9.33 / 10.54 | 98.16 / 111.89 | 2 |
| 3B search | 64.33 / 79.40 | 16.23 / 18.29 | 59.07 / 61.58 | 4 |
| 3B category search | 22.65 / 28.15 | 18.97 / 20.95 | 90.23 / 94.53 | 4 |
| 3B combined filters | 18.51 / 25.75 | 22.92 / 25.10 | 77.48 / 94.09 | 4 |
| 3B suggestions | 12.61 / 14.40 | 5.89 / 6.98 | 13.62 / 18.19 | 2 |

At 100,000 listings the broad search p95 fell from 118.05 ms to 61.58 ms and the category search p95 fell from 111.89 ms to 94.53 ms. At smaller sizes, the extra count, facet and ranking work increased latency over the 3A page. Suggestions returned in 18.19 ms p95 at 100,000 listings after materializing the indexed title candidate set once. The plan shows one trigram scan for suggestions. The 100,000-row search uses bitmap scans on the title and description indexes. The combined-filter plan uses category and text indexes before applying the remaining predicates. The facet plan walks distinct keys with the facet B-tree, then checks each key against public eligibility.

The [index storage export](../output/playwright/mission-3b/index-storage.csv) records the five indexes after each load and vacuum. The 100,000-row set used about 33.5 MiB across those indexes, including about 22.7 MiB for title and description GIN. Publishing or editing indexed fields incurs index writes. GIN bulk-loading can leave allocated pending-list pages after vacuum. The migration builds these indexes transactionally, which can block concurrent writes while building on an existing large database.

## Browser and regression verification

The [browser evidence](../output/playwright/mission-3b/index.html) covers Chromium at 360, 390, 768 and 1440 px in English LTR and Persian RTL, each in light and dark mode. The [browser workflow](../tests/browser/mission-3b.cjs) uses a dedicated migrated and demo-seeded database with the [browser fixture](../tests/browser/mission-3b-fixture.sql). Run the fixture with `psql`, start the Development host and set `MIMUK_BROWSER_URL` to its loopback URL.

```sh
node tests/browser/mission-3b.cjs
```

All 16 Chromium layout combinations passed. Browser checks also covered combined filters, filter removal, sorting, page history, scroll restoration, stale suggestions, recent-search clearing, keyboard selection, private exclusion, invalid prices, and a buyer message that remained visible after refresh. The existing browser verification passed its listing approval, purchase, role, theme and direction checks on the disposable demo database. The Release regression suite passed all 74 tests with PostgreSQL enabled, with zero skipped. Release build succeeded with zero warnings and zero errors. The model snapshot matches, and the migration was applied from Mission 3A, reverted to Mission 3A, and applied again on an isolated database. The extension stays installed on rollback because other schema objects may share it.

## Limits

Queries use up to 180 input characters and 12 normalized terms. Very short or common terms may still scan many rows. Free-text condition and currency options come from up to 100 publicly represented pairs. The database uses a UTF-8 locale with Unicode-aware letter classification. Deep offset pages require PostgreSQL to walk preceding results, and changes between page requests can shift matches across pages. Browser evidence is from desktop Chromium with emulated viewport sizes.
