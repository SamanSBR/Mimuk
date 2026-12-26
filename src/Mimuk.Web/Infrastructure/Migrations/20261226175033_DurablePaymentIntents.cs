using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DurablePaymentIntents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_payment_records_OrderId",
                table: "payment_records");

            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "payment_records",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastAttemptAtUtc",
                table: "payment_records",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderIdempotencyKey",
                table: "payment_records",
                type: "character varying(140)",
                maxLength: 140,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "payment_reconciliation_audits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ProviderStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_reconciliation_audits", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_payment_records_OrderId",
                table: "payment_records",
                column: "OrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_payment_reconciliation_audits_PaymentId_AttemptedAtUtc",
                table: "payment_reconciliation_audits",
                columns: new[] { "PaymentId", "AttemptedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payment_reconciliation_audits");

            migrationBuilder.DropIndex(
                name: "IX_payment_records_OrderId",
                table: "payment_records");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "payment_records");

            migrationBuilder.DropColumn(
                name: "LastAttemptAtUtc",
                table: "payment_records");

            migrationBuilder.DropColumn(
                name: "ProviderIdempotencyKey",
                table: "payment_records");

            migrationBuilder.CreateIndex(
                name: "IX_payment_records_OrderId",
                table: "payment_records",
                column: "OrderId");
        }
    }
}
