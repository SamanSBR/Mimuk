using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DeliveryAcceptance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AcceptedAtUtc",
                table: "marketplace_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AcceptedByUserId",
                table: "marketplace_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeliveredAtUtc",
                table: "marketplace_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DeliveredByUserId",
                table: "marketplace_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_financial_events_OrderId_EventType",
                table: "financial_events",
                columns: new[] { "OrderId", "EventType" },
                unique: true,
                filter: "\"EventType\" IN ('SimulatedPaymentConfirmed', 'SellerPayoutEligible')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_financial_events_OrderId_EventType",
                table: "financial_events");

            migrationBuilder.DropColumn(
                name: "AcceptedAtUtc",
                table: "marketplace_orders");

            migrationBuilder.DropColumn(
                name: "AcceptedByUserId",
                table: "marketplace_orders");

            migrationBuilder.DropColumn(
                name: "DeliveredAtUtc",
                table: "marketplace_orders");

            migrationBuilder.DropColumn(
                name: "DeliveredByUserId",
                table: "marketplace_orders");
        }
    }
}
