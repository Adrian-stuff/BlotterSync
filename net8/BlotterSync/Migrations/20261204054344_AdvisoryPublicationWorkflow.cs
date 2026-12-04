using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlotterSync.Migrations
{
    /// <inheritdoc />
    public partial class AdvisoryPublicationWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAtUtc",
                table: "Announcements",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Severity",
                table: "Announcements",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Stage",
                table: "Announcements",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.Sql("""
                CREATE OR REPLACE VIEW blottersync_public.active_advisories WITH (security_barrier = true) AS
                    SELECT "Message" AS message, "DatePosted" AS date_posted
                    FROM public."Announcements"
                    WHERE "IsActive"
                      AND ("Stage" IS NULL OR "Stage" = 'Published')
                      AND ("ExpiresAtUtc" IS NULL OR "ExpiresAtUtc" > (CURRENT_TIMESTAMP AT TIME ZONE 'UTC'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
            => throw new NotSupportedException("Restore a verified backup to roll back advisory visibility rules.");
    }
}
