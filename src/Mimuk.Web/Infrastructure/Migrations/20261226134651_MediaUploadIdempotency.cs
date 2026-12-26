using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MediaUploadIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ClientUploadId",
                table: "media_assets",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.CreateIndex(
                name: "IX_media_assets_OwnerId_ClientUploadId",
                table: "media_assets",
                columns: new[] { "OwnerId", "ClientUploadId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_media_assets_OwnerId_ClientUploadId",
                table: "media_assets");

            migrationBuilder.DropColumn(
                name: "ClientUploadId",
                table: "media_assets");
        }
    }
}
