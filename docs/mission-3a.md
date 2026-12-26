# Listing conversations

Open **Message seller** on a published listing, choose an optional starter or write a message, then press Send. The header bubble opens /messages for either role. Select the filter beside a thread to see only that listing. The short identifier distinguishes accounts sharing a display name. Search covers participant name, listing title and the last preview.

## Design

Mimuk already has server-interactive Blazor, Identity with GUID claims, scoped application services and EF Core on PostgreSQL. MessagingService gets the user from IActorContext and creates a short-lived unit of work per operation. Every thread query is participant-scoped. The original seller is the Identity user behind the approved shop at first send. Opening a draft creates no rows.

The Messaging migration adds conversations, chat_messages, chat_blocks and chat_reports. Apply with the existing EF update command. Back up before upgrades. Rolling back this migration drops chat data. No order, payment or settlement schema or workflow changes are involved.

* Two transaction-scoped PostgreSQL advisory locks in deterministic user-key order serialize sends and blocks involving either participant. Hash collisions can add contention. The listing is locked for share during send. Unique listing/buyer/seller and sender/attempt indexes enforce uniqueness. A retry of an unchanged message returns the committed conversation. An edit starts a new attempt.
* Each send saves the message and updates the inbox preview and latest sequence in one transaction. Identity values order messages within a serialized conversation even with equal UTC timestamps. Inbox activity uses sequence order. Concurrent independent transactions can commit in a different order.
* Post-commit invalidations carry user IDs only. The existing Blazor SignalR circuit refreshes each participant's tabs. On reconnect the circuit re-queries the inbox and reads forward from the last loaded ID. Separate increasing read cursors track the visible end of each thread. Older messages page backwards. Pages contain up to 30 rows, with projected previews, counts and authorized thumbnails. No query per inbox row is needed.
* Only published listings from approved shops accept first messages. Reserved and Sold allow existing participants to coordinate pickup or follow up. Other states or a changed seller show an unavailable, read-only snapshot of the original public details. Current public thumbnails use the existing approved-media endpoint. Private edits, moderation details and Identity contact fields are excluded.
* Text is plain Razor-encoded content, up to 2,000 UTF-16 units. The default per-account limit is 30 sends per rolling minute. Set Messaging__MessagesPerMinute to tune it. A block stops sends in both directions across listings. Reporting records one private report per reporter and thread.

## Verification

The PostgreSQL baseline passed 68 of 68 tests. The final suite passed 72 of 72 with none skipped. The Release build had zero warnings and errors. The isolated database upgraded from RefundOrderInvariant through Messaging. A second update applied nothing and EF detected no pending model changes.

Run the README PostgreSQL regression commands with MIMUK_TEST_POSTGRES set. The test harness owns temporary schemas. Set MIMUK_CHAT_TIMINGS to an output file to repeat the volume measurement. The local Release run used 1,000 conversations for one seller, 100,000 alternating messages and 40 timed sequential calls per operation after warmup. These timings include EF and new local connections with pooling disabled. They do not measure concurrent production throughput.

| Query | Median | p95 |
| --- | ---: | ---: |
| Inbox, first 30 | 32.31 ms | 40.13 ms |
| Latest 30 messages | 13.97 ms | 22.99 ms |
| Total unread | 36.04 ms | 40.83 ms |

For browser verification use a separate migrated and demo-seeded Development database. Choose a published listing owned by seller@market.test with no previous conversations. Install the existing tests/browser dependencies and Chromium. Run from repository root with MIMUK_BROWSER_URL set to the loopback host and MIMUK_LISTING set to the listing GUID. Use a new MIMUK_BROWSER_EVIDENCE_DIR to preserve captures.

```sh
node tests/browser/mission-3a.cjs
```

[Browser evidence](../output/playwright/mission-3a/index.html) covers independent authenticated buyer, second buyer and seller contexts, a second seller tab, draft preparation, replies, refresh, unread and read state, access denial, search and filters, WebSocket interruption and recovery, escaped markup, long and mixed text, reporting and blocking, and history position. Layout checks covered English and Persian in both themes at 360, 390, 768 and 1440 pixels. A supplementary check changed the isolated demo listing with no orders to Reserved, Sold and Archived, reloaded the buyer thread in Chromium, verified history and composer availability, and restored Published. The service tests cover lifecycle enforcement, concurrency, retries, rate limits and pagination.

## Limits

Live notifications are local to one server process. Multiple hosts would need shared invalidation. Listing changes outside chat appear on refresh, reconnect or subsequent chat activity. Sends always recheck current eligibility. Reports are persisted for review without a moderator queue UI. Draft and retry state live in the circuit and can be lost on a full reload. Older pages accumulate while the conversation is open. The browser checks used Chromium with a reduced viewport to simulate keyboard space. Physical keyboards on mobile devices, other browser engines and multi-host operation were not verified.
