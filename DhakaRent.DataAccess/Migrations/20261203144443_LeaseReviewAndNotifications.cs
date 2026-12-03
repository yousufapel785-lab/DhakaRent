using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class LeaseReviewAndNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LeaseConfirmedUtc",
                table: "RentalBooking",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AwaitingHandover",
                table: "Leases",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "NotificationsReadThroughUtc",
                table: "AspNetUsers",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Leases] WHERE [AwaitingHandover] = 1)
                    THROW 50001, 'Restore a backup before rolling back signed leases awaiting handover.', 1;
                """);

            migrationBuilder.DropColumn(
                name: "LeaseConfirmedUtc",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "AwaitingHandover",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "NotificationsReadThroughUtc",
                table: "AspNetUsers");
        }
    }
}
