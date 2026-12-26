\set ON_ERROR_STOP on
-- Run only against the disposable browser database after loading the demo accounts.
BEGIN;
INSERT INTO catalog_categories ("Id", "Name", "Slug", "IsActive", "SortOrder")
VALUES ('b3000000-0000-0000-0000-000000000001', 'Computing', 'discovery-computing', true, 0),
       ('b3000000-0000-0000-0000-000000000003', 'Private electronics', 'discovery-secret', true, 1);
INSERT INTO catalog_categories ("Id", "ParentId", "Name", "Slug", "IsActive", "SortOrder")
VALUES ('b3000000-0000-0000-0000-000000000002', 'b3000000-0000-0000-0000-000000000001',
        'Portable computers', 'discovery-portables', true, 0);

INSERT INTO listings ("Id", "SellerId", "CategoryId", "Title", "Description", "Condition",
                      "Price", "Currency", "SellingMethod", "Status", "CreatedAtUtc", "PublishedAtUtc")
SELECT ('b3100000-0000-0000-0000-' || lpad(i::text, 12, '0'))::uuid,
       (SELECT s."Id" FROM seller_profiles s JOIN "AspNetUsers" u ON u."Id" = s."UserId"
        WHERE u."Email" = 'seller@market.test'),
       CASE WHEN i = 43 THEN 'b3000000-0000-0000-0000-000000000003'::uuid
            ELSE 'b3000000-0000-0000-0000-000000000002'::uuid END,
       CASE i WHEN 1 THEN 'ThinkPad T14s' WHEN 2 THEN 'Lenovo ThinkPad T14'
            WHEN 3 THEN 'لپ‌تاپ لنوو ThinkPad T14s' WHEN 4 THEN 'آيفون ١٣'
            WHEN 5 THEN 'iPhone 13' WHEN 6 THEN 'سامسونگ A33'
            WHEN 43 THEN 'Private discovery secret'
            ELSE 'ThinkPad T14s laptop · ' || i END,
       'Local discovery fixture with keyboard and charger.', CASE WHEN i = 43 THEN 'Private condition' ELSE 'Verified used' END,
       250 + i, 'EUR', 0, CASE WHEN i = 43 THEN 0 ELSE 2 END,
       now() - interval '20 days', now() - interval '2 days'
FROM generate_series(1, 43) series(i);
COMMIT;
