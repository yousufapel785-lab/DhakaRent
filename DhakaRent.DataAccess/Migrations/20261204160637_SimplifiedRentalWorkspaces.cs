using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class SimplifiedRentalWorkspaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "QuotedFirstRent",
                table: "RentalBooking",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ConfirmedMoveOut",
                table: "Leases",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OwnerVerifiedUtc",
                table: "AspNetUsers",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [RentalBooking] WHERE [QuotedFirstRent] IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM [Leases] WHERE [ConfirmedMoveOut] IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM [AspNetUsers] WHERE [OwnerVerifiedUtc] IS NOT NULL)
                    THROW 50001, 'Restore a backup before rolling back recorded rental terms and owner reviews.', 1;
                """);

            migrationBuilder.DropColumn(
                name: "QuotedFirstRent",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "ConfirmedMoveOut",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "OwnerVerifiedUtc",
                table: "AspNetUsers");
        }
    }
}
