using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UiPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "UiPreferencesJson",
                table: "AspNetUsers",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UiPreferencesJson",
                table: "AspNetUsers");
        }
    }
}
