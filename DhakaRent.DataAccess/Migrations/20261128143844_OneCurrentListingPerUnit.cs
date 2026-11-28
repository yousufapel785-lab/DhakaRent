using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class OneCurrentListingPerUnit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Properties_UnitId",
                table: "Properties");

            // Prefer a moderation hold, then a published listing, then one awaiting review.
            // Keep the oldest ID within each priority so existing public links stay stable.
            migrationBuilder.Sql("""
                ;WITH Ranked AS (
                    SELECT Id, UnitId, ListingStatus, UpdatedAt,
                        ROW_NUMBER() OVER (
                            PARTITION BY UnitId
                            ORDER BY CASE ListingStatus WHEN 4 THEN 0 WHEN 2 THEN 1 WHEN 1 THEN 2 ELSE 3 END, Id
                        ) AS Position
                    FROM Properties
                    WHERE UnitId IS NOT NULL AND ListingStatus <> 5 AND ListingStatus <> 6
                )
                UPDATE Ranked SET ListingStatus = 5, UpdatedAt = SYSUTCDATETIME()
                OUTPUT 'migration', CONCAT('Duplicate listing archived (previous status ', deleted.ListingStatus, ')'),
                    CONCAT('Property/', deleted.Id, '/Unit/', deleted.UnitId), inserted.UpdatedAt
                INTO AuditEvents (ActorId, Action, Resource, OccurredAtUtc)
                WHERE Position > 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Properties_UnitId",
                table: "Properties",
                column: "UnitId",
                unique: true,
                filter: "[UnitId] IS NOT NULL AND [ListingStatus] <> 5 AND [ListingStatus] <> 6");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Properties_UnitId",
                table: "Properties");

            migrationBuilder.CreateIndex(
                name: "IX_Properties_UnitId",
                table: "Properties",
                column: "UnitId");
        }
    }
}
