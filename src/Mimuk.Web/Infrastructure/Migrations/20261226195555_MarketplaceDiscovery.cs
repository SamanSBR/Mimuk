using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mimuk.Web.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MarketplaceDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PublishedAtUtc",
                table: "listings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;

                CREATE FUNCTION mimuk_discovery_normalize(value text) RETURNS text
                LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
                AS $function$
                    SELECT trim(regexp_replace(
                        translate(lower(normalize(value, NFKC)),
                            'يكى۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩ـ',
                            'یکی01234567890123456789'),
                        '[^[:alnum:]]+', ' ', 'g'))
                $function$;

                CREATE INDEX ix_discovery_title ON listings
                    USING gin (mimuk_discovery_normalize("Title") public.gin_trgm_ops)
                    WHERE "Status" = 2;
                CREATE INDEX ix_discovery_description ON listings
                    USING gin (mimuk_discovery_normalize("Description") public.gin_trgm_ops)
                    WHERE "Status" = 2;
                CREATE INDEX ix_discovery_newest ON listings
                    ((coalesce("PublishedAtUtc", "CreatedAtUtc")) DESC, "Id")
                    WHERE "Status" = 2;
                CREATE INDEX ix_discovery_facets ON listings ("Condition", "Currency")
                    WHERE "Status" = 2;
                CREATE INDEX ix_discovery_price ON listings ("Currency", "Price")
                    WHERE "Status" = 2;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX ix_discovery_facets, ix_discovery_price, ix_discovery_newest, ix_discovery_description, ix_discovery_title;
                DROP FUNCTION mimuk_discovery_normalize(text);
                """);
            migrationBuilder.DropColumn(
                name: "PublishedAtUtc",
                table: "listings");
        }
    }
}
