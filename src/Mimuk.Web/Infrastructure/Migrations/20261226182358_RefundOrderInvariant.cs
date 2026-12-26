using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RefundOrderInvariant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_marketplace_orders_refund_state",
                table: "marketplace_orders",
                sql: "\"Status\" <> 7 OR (\"PaymentStatus\" = 3 AND \"PayoutStatus\" = 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_marketplace_orders_refund_state",
                table: "marketplace_orders");
        }
    }
}
