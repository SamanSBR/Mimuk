using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OrderLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAtUtc",
                table: "marketplace_orders",
                type: "timestamp with time zone",
                nullable: true);

            // Pre-lifecycle orders have no reliable publication history. Never
            // reopen a legacy checkout, even one created just before upgrade.
            migrationBuilder.Sql("""
                UPDATE marketplace_orders
                SET "ExpiresAtUtc" = "CreatedAtUtc" + interval '15 minutes',
                    "Status" = CASE
                        WHEN "Status" <> 0 OR "PaymentStatus" NOT IN (0, 2) THEN "Status"
                        WHEN "CreatedAtUtc" + interval '15 minutes' <= CURRENT_TIMESTAMP THEN 5
                        ELSE 6 END;
                ALTER TABLE marketplace_orders ALTER COLUMN "ExpiresAtUtc" SET NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Older versions understand Cancelled and must never resume closed attempts.
            migrationBuilder.Sql("""
                UPDATE marketplace_orders SET "Status" = 4
                WHERE "Status" IN (5, 6) OR ("Status" = 0 AND "PaymentStatus" IN (0, 2));
                """);
            migrationBuilder.DropColumn(
                name: "ExpiresAtUtc",
                table: "marketplace_orders");
        }
    }
}
