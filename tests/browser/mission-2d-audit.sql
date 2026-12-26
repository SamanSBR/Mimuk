-- Read-only verification for the fresh Mission 2D demo DB. Use psql -v order_id=<uuid>.
-- Historical installations may have completed rows from before acceptance was audited.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';

SELECT o."Id", o."Status", o."PaymentStatus", o."DeliveryStatus", o."PayoutStatus",
       o."Total", o."Currency", p."Id" AS payment_id, p."CreatedAtUtc" AS paid_at,
       o."DeliveredAtUtc", o."AcceptedAtUtc", o."BuyerId" = o."AcceptedByUserId" AS buyer_matches,
       s."UserId" = o."DeliveredByUserId" AS seller_matches
FROM marketplace_orders o
JOIN seller_profiles s ON s."Id" = o."SellerId"
JOIN payment_records p ON p."OrderId" = o."Id" AND p."Status" = 1
WHERE o."Id" = :'order_id';

SELECT "EventType", "Amount", "Currency", "PaymentId", "OccurredAtUtc"
FROM financial_events WHERE "OrderId" = :'order_id' ORDER BY "OccurredAtUtc";

SELECT "Status", "PayoutStatus", count(*) AS orders
FROM marketplace_orders GROUP BY 1, 2 ORDER BY 1, 2;

SELECT "EventType", count(*) AS events FROM financial_events GROUP BY 1 ORDER BY 1;

WITH totals AS (
    SELECT o."Id", o."Status", o."PayoutStatus", o."PaymentStatus",
           count(DISTINCT p."Id") AS confirmed,
           count(e."Id") FILTER (WHERE e."EventType" = 'SimulatedPaymentConfirmed') AS receipts,
           count(e."Id") FILTER (WHERE e."EventType" = 'SellerPayoutEligible') AS grants
    FROM marketplace_orders o
    LEFT JOIN payment_records p ON p."OrderId" = o."Id" AND p."Status" = 1
    LEFT JOIN financial_events e ON e."OrderId" = o."Id" AND e."PaymentId" = p."Id"
    GROUP BY o."Id"
)
SELECT count(*) AS inconsistent_orders FROM totals
WHERE confirmed <> ("PaymentStatus" = 1)::int OR receipts <> confirmed
   OR grants <> ("Status" = 3)::int OR grants <> ("PayoutStatus" = 1)::int
   OR grants > confirmed OR "PayoutStatus" IN (2, 3);

SELECT count(*) AS inconsistent_events
FROM financial_events e
LEFT JOIN marketplace_orders o ON o."Id" = e."OrderId"
LEFT JOIN seller_profiles s ON s."Id" = o."SellerId"
LEFT JOIN payment_records p ON p."Id" = e."PaymentId" AND p."OrderId" = o."Id"
WHERE p."Id" IS NULL OR p."Status" <> 1
   OR (e."Amount", e."Currency") <> (p."Amount", p."Currency")
   OR (e."Amount", e."Currency") <> (o."Total", o."Currency")
   OR e."EventType" NOT IN ('SimulatedPaymentConfirmed', 'SellerPayoutEligible')
   OR (e."EventType" = 'SellerPayoutEligible' AND (
       o."DeliveryStatus" <> 4 OR o."AcceptedByUserId" IS DISTINCT FROM o."BuyerId"
       OR o."DeliveredByUserId" IS DISTINCT FROM s."UserId" OR s."Id" IS NULL
       OR o."AcceptedAtUtc" IS DISTINCT FROM e."OccurredAtUtc"
       OR o."DeliveredAtUtc" IS NULL OR o."DeliveredAtUtc" < p."CreatedAtUtc"
       OR o."AcceptedAtUtc" < o."DeliveredAtUtc"));
COMMIT;
