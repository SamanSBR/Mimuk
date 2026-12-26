# Mission 3G — UI/UX transformation

## Critical assessment

The original browser audit is recorded in [mission-3g-audit.md](./mission-3g-audit.md).
The main weaknesses were:

- The homepage campaign and stock image consumed the first screen without exposing
  enough browsing value.
- Search was duplicated on desktop and ambiguous on mobile.
- Mobile navigation moved away with the page.
- Product cards spent vertical space on generic fixed-price language and used
  inconsistent no-photo fallbacks.
- Listing details made checkout visually louder than seller conversation.
- Account, identity, chat and seller surfaces used inconsistent shells and
  mixed English/Persian copy.
- Small utility controls and thin captions made the interface hard to scan.

The redesign keeps the existing moderation, authorization, financial and
transaction boundaries. It changes presentation, navigation, hierarchy and
component reuse rather than business behavior.

## Design direction

Mimuk uses a warm editorial marketplace identity inspired by the principles of
Airbnb, Divar, eBay, Telegram, Apple and Pinterest:

- Airbnb: calm spacing, intentional hierarchy and a sense of place.
- Divar: familiar local marketplace density and direct task language.
- eBay: efficient discovery and clear product information.
- Telegram: fast, low-distraction conversation.
- Apple: consistent states and attention to detail.
- Pinterest: image-first exploration and a joyful browsing rhythm.

The result is intentionally not a copy of any reference. Mimuk's identity uses
warm paper, deep forest, terracotta, saffron and a compact custom mark.

## Design system

### Core tokens

| Token | Light | Dark |
| --- | --- | --- |
| `--paper` | `#f7f3eb` | `#171a18` |
| `--surface` | `#fffdf8` | `#202522` |
| `--ink` | `#1d2925` | `#f6f1e7` |
| `--muted` | `#65716b` | `#bdc5bf` |
| `--line` | `#dedad1` | `#424944` |
| `--accent` | `#c94f32` | `#ff896b` |
| `--action` | `#245d4c` | `#2c705a` |
| `--feature` | `#f2d781` | `#cfae50` |

Semantic danger and success colors remain separate from brand colors. Focus uses
a high-visibility ring. Motion uses 120 ms/180 ms timing and a restrained easing
curve; reduced-motion preferences disable animation.

### Typography and layout

- Persian uses Noto Sans Arabic UI with natural RTL line heights.
- English uses the same local typeface with system fallbacks.
- The type scale is intentionally compact: page titles are 24–34 px, section
  titles 20–26 px and product titles 14–15 px.
- The spacing system uses an 8 px base.
- Controls use a 10 px radius; surfaces use 14 px.
- Desktop content is capped near 1200 px. Mobile uses the full available width
  with 12 px page gutters.

### Reusable components

The shared components cover product cards, favorite actions, navigation, seller
identity, listing editors, order labels and inline icons. The main stylesheet
defines buttons, form controls, cards, dialogs/panels, empty states, skeleton
loading, notices, category pills, bottom navigation and responsive behavior.

## Information architecture

- Mobile prioritizes Discover, Sell, Saved and My Mimuk in persistent bottom
  navigation.
- Desktop keeps Discover and Sell in the main navigation and account utilities
  in the top actions.
- Search is immediately visible on the homepage and search page.
- Category discovery remains a horizontal, touch-friendly row.
- Messages and notifications stay accessible from signed-in top actions.
- Seller tools expose the listing editor first; profile customization no longer
  blocks the selling task.
- Account settings and saved items are linked from the orders workspace.

## Customer-facing results

- The homepage uses a compact editorial feature, category discovery, immediate
  search and image-first product cards.
- Search keeps URL filters, keyboard suggestions and scroll context while
  reducing visual noise.
- Listing details promote seller conversation without removing the separate
  checkout and financial disclosure.
- Messaging retains its scannable inbox and full-screen mobile conversation.
- Listing creation has a visible 1-of-2/2-of-2 progression, draft continuation
  and explicit preview/submission.
- Identity, account, order, seller and notification views share the same shell,
  spacing, states and RTL behavior.

## Measured before/after

The browser driver used the same local database, viewport and Chromium build.
The following values are from `output/playwright/mission-3g/{before,after}/metrics.json`.

| Viewport / screen | Before | After |
| --- | --- | --- |
| 390 px homepage first card Y | 700 px | 409 px |
| 390 px homepage complete cards | 0 | 4 |
| 320 px homepage first card Y | 798 px | 434 px |
| 320 px homepage complete cards | 0 | 2 |
| 1440 px homepage first card Y | 891 px | 475 px |
| 1440 px homepage complete cards | 0 | 5 |
| 390 px search first card Y | 352 px | 246 px |
| 390 px search complete cards | 4 | 4 |
| 390 px homepage layout shift | 0.033 | 0 |

The interaction count for finding a listing and opening seller conversation
remains two taps from the homepage: listing, then message seller. The improvement
is discoverability, not a new click shortcut. Listing creation now starts at the
editor immediately, removing the prior profile-picture step before the form.

## Decisions and rejected alternatives

- Kept a single search entry instead of duplicate desktop and mobile search
  controls.
- Kept the persistent mobile bottom navigation instead of an always-visible
  desktop-style header.
- Used a compact editorial feature rather than a large campaign or oversized
  heading.
- Used one shared card component instead of separate homepage and search cards.
- Kept the existing CMS banner fields, but prevented English fallback content
  from appearing in Persian.
- Rejected gradients, decorative icons and extra cards in favor of direct
  hierarchy and restrained color.
- Rejected an all-purpose "account" destination because frequent buyer and
  seller tasks need direct routes.

## Remaining weaknesses

- The demo database contains many listings without approved photos. The no-photo
  state is honest but visually repetitive.
- The homepage campaign remains CMS-editable and can still be written with
  excessively long copy.
- Physical-device testing is not represented by Chromium viewport emulation.
- The browser evidence does not replace a formal accessibility audit or a
  participant study.
- The current browser test checks overflow and layout metrics but does not run
  an automated WCAG scanner.

## Physical-device recommendations

Test on at least one low-end Android device, one modern iPhone and one compact
Android phone. Confirm:

- Touch target comfort and accidental taps at 320–360 px.
- Virtual keyboard behavior in search, listing creation and message composition.
- Safe-area behavior on iPhone and Android gesture navigation.
- Font rendering for mixed Persian/English text.
- Back navigation and browsing-context restoration.
- Long Persian titles, prices and seller names.
- Dark-theme contrast under bright outdoor light.

## Verification

The final browser matrix covers 320, 360, 390, 430, 768, 1024 and 1440 px,
English/Persian, and light/dark themes for the homepage and search. The same
driver captures listing details, shop, seller workspace, identity, account,
messages, notifications and order views at mobile size.
