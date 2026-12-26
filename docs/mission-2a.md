# Mission 2A status

A media asset schema, private local filesystem storage, image validation and derived WebP variants, listing associations, a seller upload control, product card/detail rendering and an initial administrator media route were added. The existing Release build passes and the previous 18 regression tests pass. The ListingMedia migration applied to the isolated `mimuk_1c_evidence` database while preserving its prior records.

## Storage

Set `Media:Root` to an absolute directory outside the web root. The default is `src/Mimuk.Web/App_Data/media`. Install `ffmpeg` and `ffprobe` on the application host. No upload originals are persisted. Stored keys are random 32-character hexadecimal strings. The storage interface accepts key/variant pairs and is designed to allow a later object-storage adapter.

## Mission 2A.1

Apply the additive MediaReplacement migration before starting. Keep a dedicated, access-controlled media root per database. Do not mount it under any static server or share it between database clones. Back it up with the database.

Approved sellers can upload to their own listings and submit replacements from /sell for published listings. Administrators review images at /admin/media. All four public sizes require approval, a published listing and matching approved seller ownership on every request. Private previews require the Administrator role. Both routes use no-store. Removal revokes future reads immediately. It cannot revoke downloaded copies.

Rejection detaches a pending image and keeps it available for private review. Replacement approval transfers the original slot and cover flag in a single transaction. Removal keeps an audit trail. The application serializes media mutations with PostgreSQL table locks, including during local variant writes. Processing runs before acquiring these locks.

## Operator cleanup

Run against the intended database and matching storage root. Default mode inspects associations and variant sizes and lists eligible storage keys without deleting anything.

```sh
dotnet run --project src/Mimuk.Web -c Release -- --media-cleanup
# After reviewing the report and checking backups
dotnet run --project src/Mimuk.Web -c Release -- --media-cleanup --apply
```

Cleanup rechecks the database under lock. It requires an upload marker and matching UploadStarted audit reservation, and marker and files older than 24 hours. Age is measured from file writes, not removal. Only interrupted writes without an Uploaded event or unlinked Removed assets qualify. The sweep deletes recognized variants and temporary files before the marker, preserving database history. Repeat after interruption. Unknown files, unmarked legacy directories, inconsistent links, active assets and rejected images are retained. Review legacy files and reported discrepancies manually. Size checks cannot detect same-size corruption. Normal processing removes scratch files in a finally block. Hard process termination can leave private scratch directories for OS temp maintenance.

## Local verification

The Release build completed with zero warnings and errors. All 21 tests passed with PostgreSQL enabled. Cases include malformed input, size limits, WebP decoding, roles, direct access, missing files, replacement rollback, failed upload persistence and repeatable cleanup. The synthetic chart was generated with ffmpeg testsrc at 640×360.

Follow tests/browser/README.md using an isolated seeded host and private Media__Root. Run both the standard workflow and the media check from tests/browser with MIMUK_BROWSER_URL set. The media script assumes exclusive use of the newest moderation card and creates demo records.

```sh
npm run verify
node media.cjs
```

Both Chromium workflows passed. The listing was published before testing pending image access. See the [request results](../output/playwright/mission-2a1/workflow.txt), [private preview](../output/playwright/mission-2a1/preview.png), [approved listing](../output/playwright/mission-2a1/approved.png) and [removed listing](../output/playwright/mission-2a1/removed.png).

## Remaining work

Listing submission precedes photo upload, so a failed batch can leave a pending listing and earlier successful photos. Mission 2A.2 should prioritize retry on the existing listing, scoped locking under concurrent load, batched card queries and an explicit retention policy for rejected and legacy files. Seller ordering controls, cover picker, byte progress, gallery enhancements, audit viewer, licensed photography and the full visual matrix remain outside this verification.

## Mission 2A.2 completion status

### Implemented

- Seller managers create local object URL previews immediately, show per-file pending/uploading/completed/failed status with byte progress, retry a failed file, and revoke object URLs when a file completes, is dismissed, or its component is disposed.
- Uploads carry a stable client token so retrying the same selected file returns the existing asset/listing association. The browser acceptance retried after refreshing the seller page and ended with exactly five associations.
- Sellers can reorder images, set the current cover, or designate a pending replacement cover. A replacement keeps the current approved image available until approval. Approval transfers its slot and requested cover atomically. Rejected replacements leave the approved original visible.
- The moderation queue shows listing title, seller store and email, cover state, rejection reason and a side-by-side original/proposed replacement preview. Previews are private and role protected.
- Home and search load cover IDs in one batched lookup per page. Media mutations use transaction-scoped PostgreSQL advisory locks per listing and asset. This avoids serializing unrelated listings while retaining transaction boundaries.
- `MediaAsset.ClientUploadId` is unique per owner. The additive migration assigns existing rows generated IDs so existing assets remain distinct.

### Security decisions

- Pending, rejected and removed assets are not publicly addressable, including generated variants. Public reads require approved asset status, an approved seller, a published listing and an active listing association.
- Private previews require the Administrator role or the owning authenticated seller. An attempted private preview by another signed-in user returned 404.
- An unapproved replacement never displaces the prior approved image. Cover switching happens only after approval inside the moderation transaction.
- Cleanup retains referenced, rejected, unknown, unmarked and inconsistent files. It reports by default, rechecks under lock when applying, and only removes marked stale interrupted uploads or unlinked removed assets. A repeated cleanup is safe.

### Acceptance checklist

| Requirement | Result | Evidence |
| --- | --- | --- |
| Immediate preview, progress and individual file states | PASS | `tests/browser/mission-2a2-acceptance.cjs`, `seller-failed.png` |
| Failed upload recovery and retry without duplicate associations | PASS | Five selected, one intentionally invalid, retry after refresh, five initial associations |
| Reorder, cover change and persistence after refresh | PASS | Acceptance script assertions |
| Admin identity, listing, cover, status, rejection reason and replacement comparison | PASS | `admin-replacement-comparison.png` |
| Seller cannot preview another seller's pending asset | PASS | Acceptance script receives 404 for another user's private route |
| Buyer cannot view pending media; buyer can after approval | PASS | Acceptance script checks moderation then buyer detail/gallery |
| Replacement approval and rejection | PASS | `mission-2a2-replacement.cjs`; rejection retains current public image |
| Buyer gallery, fullscreen, zoom and keyboard controls | PASS | `buyer-gallery.png` and acceptance assertions |
| 360, 390, 768 and 1440 widths × light/dark × LTR/RTL on seller, admin and buyer | PASS | 48 focused screenshots under `output/playwright/mission-2a2/matrix`; no horizontal overflow |
| Representative screenshots visually inspected | PASS | Seller, admin replacement, and buyer gallery screenshots reviewed |
| Independent listing concurrency and PostgreSQL lock contention measured | PASS | See performance measurements below |
| Release build and complete regression suite | PASS | Release build: zero warnings/errors; PostgreSQL suite: 23 passed |

Run the browser evidence against the local seeded host with `MIMUK_BROWSER_URL` set. `mission-2a2-acceptance.cjs` creates the five-image listing and verifies moderation, gallery controls, persistence and private access. Pass its printed listing title to `mission-2a2-replacement.cjs` for replacement rejection and approval. `mission-2a2-matrix.cjs` takes the listing ID and title and captures the 48 responsive states.

### Automated tests

The test count had remained at 21 because earlier additions extended assertions inside existing test methods. Those assertions improved coverage but did not create independently counted test cases. This completion adds separately identifiable progress-stream and concurrent-media regression tests, raising the suite from 21 to 23.

The full Release suite passed: 23 passed, 0 failed, 0 skipped. The suite includes media upload and validation, variant generation, ownership, admin access, private/public access, approval/rejection, replacement moderation, retry idempotency, protected references, repeatable cleanup and failure recovery. Two independent listings are uploaded concurrently in a PostgreSQL-backed performance test.

### Performance measurements

Measurements came from EF command logs against the same local PostgreSQL database and a detached checkout of commit `214ae9a` for baseline. Durations are observed command times, not end-to-end page timings.

| Workload | Commit `214ae9a` | Current |
| --- | ---: | ---: |
| Homepage cover/media lookup count | 16 queries, about 2 ms each | 1 batched query, 2 ms |
| Search cover/media lookup count | 5 queries, about 2–3 ms each | 1 batched query, 3 ms |
| Four concurrent independent-listing uploads | 988.0 ms total; 47 lock-wait samples; max 3 waiting sessions | 498.1 ms total; 0 lock-wait samples; max 0 waiting sessions |

Concurrent timings include image decode and variant writes and are single local runs. They show this sample's lock contention was removed; they do not establish production throughput or tail latency. The lock strategy was changed only after the PostgreSQL sample showed contention on independent listings.

### Remaining limitations

- Progress reflects bytes read from the browser upload stream; it does not measure storage durability or later image processing time.
- Browser workflow and performance runs use local synthetic fixtures and a seeded local PostgreSQL instance. No production-like load or physical device run was performed.
- A hard process kill can leave private scratch files for OS temporary-directory maintenance. Cleanup size checks cannot detect same-size corruption.
- The broad seller page contains existing seeded listings and orders. Responsive checks focused screenshots on the target listing manager, moderation card or buyer gallery to avoid unrelated seeded content.

### Recommendations

- Run the same concurrency benchmark with production-representative image sizes and more independent listings before choosing deployment pool or storage capacity.
- Keep the client upload token in the public API contract if uploads later move to a background-processing queue.
- Add operational alerts for cleanup discrepancies and repeated image-processing failures before enabling automated cleanup in production.
