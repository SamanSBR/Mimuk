using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DisputesAndRefunds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_financial_events_OrderId_EventType",
                table: "financial_events");

            migrationBuilder.AddColumn<Guid>(
                name: "RecordedByUserId",
                table: "financial_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "order_disputes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    BuyerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    OpenedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    OpenedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ResolutionRequestedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolutionRequestedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolutionReason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_disputes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_order_disputes_marketplace_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "marketplace_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "order_dispute_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DisputeId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Explanation = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_dispute_messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_order_dispute_messages_order_disputes_DisputeId",
                        column: x => x.DisputeId,
                        principalTable: "order_disputes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "refund_operations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisputeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderIdempotencyKey = table.Column<string>(type: "character varying(140)", maxLength: 140, nullable: false),
                    ProviderReference = table.Column<string>(type: "character varying(180)", maxLength: 180, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastAttemptAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConfirmedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refund_operations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_refund_operations_marketplace_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "marketplace_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_refund_operations_order_disputes_DisputeId",
                        column: x => x.DisputeId,
                        principalTable: "order_disputes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_refund_operations_payment_records_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "payment_records",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "refund_reconciliation_audits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RefundOperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ProviderStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refund_reconciliation_audits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_refund_reconciliation_audits_refund_operations_RefundOperat~",
                        column: x => x.RefundOperationId,
                        principalTable: "refund_operations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_financial_events_OrderId_EventType",
                table: "financial_events",
                columns: new[] { "OrderId", "EventType" },
                unique: true,
                filter: "\"EventType\" IN ('SimulatedPaymentConfirmed', 'SellerPayoutEligible', 'SimulatedRefundIssued')");

            migrationBuilder.CreateIndex(
                name: "IX_financial_events_single_settlement_outcome",
                table: "financial_events",
                column: "OrderId",
                unique: true,
                filter: "\"EventType\" IN ('SellerPayoutEligible', 'SimulatedRefundIssued')");

            migrationBuilder.CreateIndex(
                name: "IX_order_dispute_messages_DisputeId_CreatedAtUtc",
                table: "order_dispute_messages",
                columns: new[] { "DisputeId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_order_disputes_BuyerId_OpenedAtUtc",
                table: "order_disputes",
                columns: new[] { "BuyerId", "OpenedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_order_disputes_one_active_per_order",
                table: "order_disputes",
                column: "OrderId",
                unique: true,
                filter: "\"Status\" IN (0, 1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_refund_operations_DisputeId",
                table: "refund_operations",
                column: "DisputeId");

            migrationBuilder.CreateIndex(
                name: "IX_refund_operations_OrderId",
                table: "refund_operations",
                column: "OrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_refund_operations_PaymentId",
                table: "refund_operations",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_refund_operations_ProviderIdempotencyKey",
                table: "refund_operations",
                column: "ProviderIdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_refund_reconciliation_audits_RefundOperationId_AttemptedAtU~",
                table: "refund_reconciliation_audits",
                columns: new[] { "RefundOperationId", "AttemptedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "order_dispute_messages");

            migrationBuilder.DropTable(
                name: "refund_reconciliation_audits");

            migrationBuilder.DropTable(
                name: "refund_operations");

            migrationBuilder.DropTable(
                name: "order_disputes");

            migrationBuilder.DropIndex(
                name: "IX_financial_events_OrderId_EventType",
                table: "financial_events");

            migrationBuilder.DropIndex(
                name: "IX_financial_events_single_settlement_outcome",
                table: "financial_events");

            migrationBuilder.DropColumn(
                name: "RecordedByUserId",
                table: "financial_events");

            migrationBuilder.CreateIndex(
                name: "IX_financial_events_OrderId_EventType",
                table: "financial_events",
                columns: new[] { "OrderId", "EventType" },
                unique: true,
                filter: "\"EventType\" IN ('SimulatedPaymentConfirmed', 'SellerPayoutEligible')");
        }
    }
}
