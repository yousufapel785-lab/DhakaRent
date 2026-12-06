using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyOwnerRenewals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "PreviousFrom",
                table: "OwnerSubscription",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PreviousThrough",
                table: "OwnerSubscription",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "RenewalMonth",
                table: "AccountingPayment",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountingPayment_OwnerId_RenewalMonth",
                table: "AccountingPayment",
                columns: new[] { "OwnerId", "RenewalMonth" },
                unique: true,
                filter: "[RenewalMonth] IS NOT NULL AND [Status] IN (0,1,3,4,6)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [AccountingPayment] WHERE [RenewalMonth] IS NOT NULL)
                    THROW 50001, 'Restore a backup before removing recorded monthly renewal terms.', 1;
                """);
            migrationBuilder.DropIndex(
                name: "IX_AccountingPayment_OwnerId_RenewalMonth",
                table: "AccountingPayment");

            migrationBuilder.DropColumn(
                name: "PreviousFrom",
                table: "OwnerSubscription");

            migrationBuilder.DropColumn(
                name: "PreviousThrough",
                table: "OwnerSubscription");

            migrationBuilder.DropColumn(
                name: "RenewalMonth",
                table: "AccountingPayment");
        }
    }
}
