-- Read-only order and global financial invariants for the Mission 2F.2 browser run.
-- Invoke psql with -v order_id=<uuid>.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';

SELECT o."Id", o."Status", o."PaymentStatus", o."DisputeStatus", o."PayoutStatus",
       o."Total" AS order_amount, o."Currency" AS order_currency,
       p."Status" AS payment_status, p."ProviderIdempotencyKey", p."ProviderReference",
       p."Amount" AS payment_amount, p."Currency" AS payment_currency,
       p."ProviderAmount", p."ProviderCurrency",
       r."Status" AS refund_status, r."ProviderIdempotencyKey" AS refund_key,
       r."ProviderReference" AS refund_reference, r."Amount" AS refund_amount,
       r."Currency" AS refund_currency
FROM marketplace_orders o
LEFT JOIN payment_records p ON p."OrderId" = o."Id"
LEFT JOIN refund_operations r ON r."OrderId" = o."Id"
WHERE o."Id" = :'order_id';

SELECT "EventType", "Amount", "Currency", "PaymentId", "RecordedByUserId", "OccurredAtUtc"
FROM financial_events WHERE "OrderId" = :'order_id' ORDER BY "OccurredAtUtc", "EventType";

SELECT "Outcome", "ProviderStatus", "AttemptedAtUtc", "Detail"
FROM payment_reconciliation_audits a JOIN payment_records p ON p."Id" = a."PaymentId"
WHERE p."OrderId" = :'order_id' ORDER BY "AttemptedAtUtc";
SELECT "Outcome", "ProviderStatus", "AttemptedAtUtc", "Detail"
FROM refund_reconciliation_audits a JOIN refund_operations r ON r."Id" = a."RefundOperationId"
WHERE r."OrderId" = :'order_id' ORDER BY "AttemptedAtUtc";

SELECT count(*) FILTER (WHERE p."Status" = 1 AND p."ProviderIdempotencyKey" <> '') AS confirmed_provider_payments,
       count(*) FILTER (WHERE p."Status" = 1 AND p."ProviderIdempotencyKey" <> '' AND NOT EXISTS
           (SELECT 1 FROM financial_events e WHERE e."PaymentId" = p."Id" AND e."EventType" = 'SimulatedPaymentConfirmed')) AS missing_payment_events,
       (SELECT count(*) FROM (SELECT "OrderId" FROM payment_records WHERE "Status" = 1 GROUP BY "OrderId" HAVING count(*) > 1) d) AS duplicate_confirmed_charges,
       (SELECT count(*) FROM (SELECT "OrderId", "EventType" FROM financial_events GROUP BY 1,2 HAVING count(*) > 1) d) AS duplicate_financial_events
FROM payment_records p;

SELECT count(*) FILTER (WHERE r."Status" = 2) AS confirmed_refunds,
       count(*) FILTER (WHERE r."Status" = 2 AND NOT EXISTS
           (SELECT 1 FROM financial_events e WHERE e."OrderId" = r."OrderId" AND e."EventType" = 'SimulatedRefundIssued')) AS missing_refund_events,
       (SELECT count(*) FROM (SELECT "OrderId" FROM refund_operations WHERE "Status" = 2 GROUP BY "OrderId" HAVING count(*) > 1) d) AS duplicate_confirmed_refunds,
       (SELECT count(*) FROM marketplace_orders o WHERE o."Status" = 7 AND (o."PayoutStatus" <> 0 OR EXISTS
           (SELECT 1 FROM financial_events e WHERE e."OrderId" = o."Id" AND e."EventType" = 'SellerPayoutEligible'))) AS refunded_with_payout,
       (SELECT count(*) FROM marketplace_orders o WHERE o."DisputeStatus" = 1 AND (o."PayoutStatus" <> 0 OR EXISTS
           (SELECT 1 FROM financial_events e WHERE e."OrderId" = o."Id" AND e."EventType" = 'SellerPayoutEligible'))) AS active_disputes_with_payout
FROM refund_operations r;

SELECT "Status", count(*) AS seeded_or_live_rows,
       count(*) FILTER (WHERE "ProviderIdempotencyKey" = '') AS demo_history_without_provider_key,
       count(*) FILTER (WHERE "ProviderIdempotencyKey" <> '') AS keyed_provider_operations
FROM payment_records GROUP BY "Status" ORDER BY "Status";
COMMIT;
