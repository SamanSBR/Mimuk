# Mission 2A status

A media asset schema, private local filesystem storage, image validation and derived WebP variants, listing associations, a seller upload control, product card/detail rendering and an initial administrator media route were added. The existing Release build passes and the previous 18 regression tests pass. The ListingMedia migration applied to the isolated `mimuk_1c_evidence` database while preserving its prior records.

## Storage

Set `Media:Root` to an absolute directory outside the web root. The default is `src/Mimuk.Web/App_Data/media`. Install `ffmpeg` and `ffprobe` on the application host. No upload originals are persisted. Stored keys are random 32-character hexadecimal strings. The storage interface accepts key/variant pairs and is designed to allow a later object-storage adapter.

## Current limitations requiring follow-up

This implementation has not completed the requested seller drag-and-drop ordering controls, accessible reorder buttons, cover picker, upload progress by bytes, admin private preview, moderation-aware replacement flow, safe orphan cleanup, audit viewer, or complete gallery touch/keyboard/zoom behavior. The administrative media grid is initial only. The seller form submits the listing before uploading, so an upload error leaves a listing awaiting review. Existing public images are not automatically reviewed when a listing changes.

No third-party product photography was imported. Current demo photography coverage is zero. No asset license records exist yet. Importing arbitrary web images would not meet the relevance and licensing requirements. A repeatable, licensed local import command is still needed. The placeholder remains visible for listings without approved media.

Do not treat this implementation as a finished Phase 2A release. The verification above covers build, regression and migration only. The full browser workflow and visual matrix from the mission remain to be done.
