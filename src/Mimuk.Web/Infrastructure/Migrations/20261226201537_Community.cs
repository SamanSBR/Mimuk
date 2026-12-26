using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Community : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PictureId",
                table: "seller_profiles",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "favorites",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ListingId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_favorites", x => new { x.UserId, x.ListingId });
                    table.ForeignKey(
                        name: "FK_favorites_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_favorites_listings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "listings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "notifications",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Resource = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Read = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "saved_searches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(180)", maxLength: 180, nullable: false),
                    Url = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_saved_searches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_saved_searches_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "seller_reviews",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Stars = table.Column<int>(type: "integer", nullable: false),
                    Body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_seller_reviews", x => x.OrderId);
                    table.CheckConstraint("review_stars", "\"Stars\" BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_seller_reviews_marketplace_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "marketplace_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_favorites_ListingId",
                table: "favorites",
                column: "ListingId");

            migrationBuilder.CreateIndex(
                name: "IX_notifications_UserId_Id",
                table: "notifications",
                columns: new[] { "UserId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_notifications_UserId_Read",
                table: "notifications",
                columns: new[] { "UserId", "Read" });

            migrationBuilder.CreateIndex(
                name: "IX_saved_searches_UserId_Url",
                table: "saved_searches",
                columns: new[] { "UserId", "Url" },
                unique: true);

            // Capture committed transitions, including bulk expiry and invalidation. The
            // source row's unique key or a real change of state gates each delivery.
            migrationBuilder.Sql("""
                CREATE FUNCTION mimuk_notice(recipient uuid, event_kind text, target uuid)
                RETURNS void LANGUAGE plpgsql AS $$
                BEGIN
                  IF recipient IS NULL THEN RETURN; END IF;
                  INSERT INTO notifications ("UserId","Kind","Resource","CreatedUtc","Read")
                    VALUES (recipient,event_kind,target,clock_timestamp(),false);
                  PERFORM pg_notify('mimuk_notice', recipient::text);
                END $$;

                CREATE FUNCTION mimuk_events() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                  shop uuid;
                  buyer uuid;
                  target uuid;
                  event_kind text;
                BEGIN
                  CASE TG_TABLE_NAME
                    WHEN 'chat_messages' THEN
                      SELECT CASE WHEN "BuyerId" = NEW."SenderId" THEN "SellerId" ELSE "BuyerId" END
                        INTO buyer FROM conversations WHERE "Id" = NEW."ConversationId";
                      PERFORM mimuk_notice(buyer,'message',NEW."ConversationId");
                    WHEN 'listings' THEN
                      SELECT "UserId" INTO shop FROM seller_profiles WHERE "Id" = NEW."SellerId";
                      PERFORM mimuk_notice(shop,CASE NEW."Status" WHEN 2 THEN 'approved' ELSE 'rejected' END,NEW."Id");
                    WHEN 'seller_reviews' THEN
                      SELECT s."UserId", s."Id" INTO shop,target FROM marketplace_orders o
                        JOIN seller_profiles s ON s."Id" = o."SellerId" WHERE o."Id" = NEW."OrderId";
                      PERFORM mimuk_notice(shop,'review',target);
                    WHEN 'marketplace_orders' THEN
                      -- Orders without a confirmed purchase are private to the buyer.
                      PERFORM mimuk_notice(NEW."BuyerId",'order-' || NEW."Status",NEW."Id");
                      IF NEW."Status" IN (1,2,3,7) THEN
                        SELECT "UserId" INTO shop FROM seller_profiles WHERE "Id" = NEW."SellerId";
                        PERFORM mimuk_notice(shop,'sale-' || NEW."Status",NEW."Id");
                      END IF;
                    WHEN 'order_dispute_messages' THEN
                      SELECT d."OrderId", d."BuyerId" INTO target,buyer FROM order_disputes d
                        WHERE d."Id" = NEW."DisputeId";
                      PERFORM mimuk_notice(buyer,'reply',target);
                    WHEN 'order_disputes' THEN
                      SELECT s."UserId" INTO shop FROM marketplace_orders o
                        JOIN seller_profiles s ON s."Id" = o."SellerId" WHERE o."Id" = NEW."OrderId";
                      event_kind := 'dispute-' || NEW."Status";
                      IF TG_OP = 'UPDATE' THEN
                        PERFORM mimuk_notice(NEW."BuyerId",event_kind,NEW."OrderId");
                      END IF;
                      PERFORM mimuk_notice(shop,'sale-' || event_kind,NEW."OrderId");
                  END CASE;
                  RETURN NULL;
                END $$;

                CREATE TRIGGER notify_chat AFTER INSERT ON chat_messages FOR EACH ROW EXECUTE FUNCTION mimuk_events();
                CREATE TRIGGER notify_listing AFTER UPDATE OF "Status" ON listings
                  FOR EACH ROW WHEN (OLD."Status" = 1 AND NEW."Status" IN (2,3)) EXECUTE FUNCTION mimuk_events();
                CREATE TRIGGER notify_review AFTER INSERT ON seller_reviews FOR EACH ROW EXECUTE FUNCTION mimuk_events();
                CREATE TRIGGER notify_order AFTER UPDATE OF "Status" ON marketplace_orders
                  FOR EACH ROW WHEN (OLD."Status" <> NEW."Status") EXECUTE FUNCTION mimuk_events();
                CREATE TRIGGER notify_open AFTER INSERT ON order_disputes FOR EACH ROW EXECUTE FUNCTION mimuk_events();
                CREATE TRIGGER notify_dispute AFTER UPDATE OF "Status" ON order_disputes
                  FOR EACH ROW WHEN (OLD."Status" <> NEW."Status") EXECUTE FUNCTION mimuk_events();
                CREATE TRIGGER notify_reply AFTER INSERT ON order_dispute_messages
                  FOR EACH ROW WHEN (NEW."Role" = 1) EXECUTE FUNCTION mimuk_events();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER notify_chat ON chat_messages;
                DROP TRIGGER notify_listing ON listings;
                DROP TRIGGER notify_review ON seller_reviews;
                DROP TRIGGER notify_order ON marketplace_orders;
                DROP TRIGGER notify_open ON order_disputes;
                DROP TRIGGER notify_dispute ON order_disputes;
                DROP TRIGGER notify_reply ON order_dispute_messages;
                DROP FUNCTION mimuk_events();
                DROP FUNCTION mimuk_notice(uuid,text,uuid);
                """);
            migrationBuilder.DropTable(name: "favorites");

            migrationBuilder.DropTable(
                name: "notifications");

            migrationBuilder.DropTable(
                name: "saved_searches");

            migrationBuilder.DropTable(
                name: "seller_reviews");

            migrationBuilder.DropColumn(
                name: "PictureId",
                table: "seller_profiles");
        }
    }
}
