-- Read-only financial reconciliation for one fresh Mission 2E browser order.
-- Invoke psql with -v order_id=<uuid>.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';

SELECT o."Id", o."Status", o."PaymentStatus", o."DisputeStatus", o."PayoutStatus",
       o."Total" AS order_amount, o."Currency" AS order_currency,
       d."Id" AS dispute_id, d."Status" AS dispute_state,
       d."BuyerId" AS dispute_buyer, d."ResolvedByUserId" AS resolved_by,
       p."Id" AS payment_id, p."Status" AS payment_state,
       p."Amount" AS original_amount, p."Currency" AS original_currency,
       r."Id" AS refund_operation_id, r."Status" AS refund_state,
       r."Amount" AS refund_amount, r."Currency" AS refund_currency,
       r."ProviderReference", r."ProviderIdempotencyKey"
FROM marketplace_orders o
LEFT JOIN order_disputes d ON d."OrderId" = o."Id"
LEFT JOIN payment_records p ON p."OrderId" = o."Id" AND p."Status" = 1
LEFT JOIN refund_operations r ON r."OrderId" = o."Id"
WHERE o."Id" = :'order_id';

SELECT "EventType", "Amount", "Currency", "PaymentId", "RecordedByUserId", "OccurredAtUtc"
FROM financial_events WHERE "OrderId" = :'order_id' ORDER BY "OccurredAtUtc", "EventType";

SELECT a."Outcome", a."ProviderStatus", a."AttemptedAtUtc", a."Detail"
FROM refund_reconciliation_audits a
JOIN refund_operations r ON r."Id" = a."RefundOperationId"
WHERE r."OrderId" = :'order_id' ORDER BY a."AttemptedAtUtc";

WITH target AS (
    SELECT o."Id", o."Status", o."PayoutStatus", o."DisputeStatus", o."PaymentStatus",
           (SELECT count(*) FROM payment_records p WHERE p."OrderId" = o."Id" AND p."Status" = 1) AS confirmed_payments,
           (SELECT count(*) FROM financial_events e WHERE e."OrderId" = o."Id" AND e."EventType" = 'SimulatedPaymentConfirmed') AS payment_events,
           (SELECT count(*) FROM financial_events e WHERE e."OrderId" = o."Id" AND e."EventType" = 'SimulatedRefundIssued') AS refund_events,
           (SELECT count(*) FROM financial_events e WHERE e."OrderId" = o."Id" AND e."EventType" = 'SellerPayoutEligible') AS payout_events,
           (SELECT count(*) FROM refund_operations r WHERE r."OrderId" = o."Id" AND r."Status" = 2) AS confirmed_refunds
    FROM marketplace_orders o WHERE o."Id" = :'order_id'
)
SELECT *,
       (confirmed_payments = 1 AND payment_events = 1
        AND refund_events = 1 AND payout_events = 0 AND confirmed_refunds = 1
        AND "Status" = 7 AND "PaymentStatus" = 3 AND "DisputeStatus" = 2
        AND "PayoutStatus" = 0) AS expected_refund_invariants
FROM target;

SELECT count(*) AS global_refund_payout_conflicts
FROM marketplace_orders o
WHERE o."Status" = 4 AND (o."PayoutStatus" <> 0 OR EXISTS (
    SELECT 1 FROM financial_events e WHERE e."OrderId" = o."Id" AND e."EventType" = 'SellerPayoutEligible'));

SELECT count(*) AS active_disputes_with_payout_eligibility
FROM marketplace_orders o
WHERE o."DisputeStatus" = 1 AND (o."PayoutStatus" <> 0 OR EXISTS (
    SELECT 1 FROM financial_events e WHERE e."OrderId" = o."Id" AND e."EventType" = 'SellerPayoutEligible'));
COMMIT;
