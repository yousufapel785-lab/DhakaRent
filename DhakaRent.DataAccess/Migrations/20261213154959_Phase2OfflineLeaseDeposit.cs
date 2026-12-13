using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class Phase2OfflineLeaseDeposit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OfflineDepositMethod",
                table: "Leases",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OfflineDepositReceived",
                table: "Leases",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "OfflineDepositReceivedOn",
                table: "Leases",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OfflineDepositRecordedUtc",
                table: "Leases",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OfflineDepositReference",
                table: "Leases",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OfflineDepositMethod",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "OfflineDepositReceived",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "OfflineDepositReceivedOn",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "OfflineDepositRecordedUtc",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "OfflineDepositReference",
                table: "Leases");
        }
    }
}
