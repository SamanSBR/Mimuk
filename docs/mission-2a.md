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
