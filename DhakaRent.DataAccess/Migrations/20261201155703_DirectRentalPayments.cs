using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class DirectRentalPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "FinalRentCreditMonth",
                table: "Leases",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DirectTerms",
                table: "RentalBooking",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "MerchantStore",
                table: "RentalBooking",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AdvanceRefundDue",
                table: "Leases",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "AdvanceRefundReceipt",
                table: "Leases",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LastMonthPrepaid",
                table: "Leases",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "UtilitiesPosted",
                table: "Invoices",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "OwnerGatewayStore",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OwnerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    StoreId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ProtectedPassword = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnerGatewayStore", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OwnerGatewayStore_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TenancyPayment",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RentalBookingId = table.Column<int>(type: "int", nullable: false),
                    RentInvoiceId = table.Column<int>(type: "int", nullable: true),
                    Reference = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    RefundDue = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RefundReceipt = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    PaidUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CheckoutUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenancyPayment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TenancyPayment_Invoices_RentInvoiceId",
                        column: x => x.RentInvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TenancyPayment_RentalBooking_RentalBookingId",
                        column: x => x.RentalBookingId,
                        principalTable: "RentalBooking",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OwnerGatewayStore_OwnerId_StoreId",
                table: "OwnerGatewayStore",
                columns: new[] { "OwnerId", "StoreId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TenancyPayment_Reference",
                table: "TenancyPayment",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TenancyPayment_RentalBookingId",
                table: "TenancyPayment",
                column: "RentalBookingId",
                unique: true,
                filter: "[RentInvoiceId] IS NULL AND [Status] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TenancyPayment_RentInvoiceId",
                table: "TenancyPayment",
                column: "RentInvoiceId",
                unique: true,
                filter: "[RentInvoiceId] IS NOT NULL AND [Status] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [RentalBooking] WHERE [DirectTerms] = 1)
                    OR EXISTS (SELECT 1 FROM [OwnerGatewayStore])
                    OR EXISTS (SELECT 1 FROM [TenancyPayment])
                    THROW 50001, 'Direct rental records exist. Restore a backup to roll back this migration.', 1;
                """);

            migrationBuilder.DropTable(
                name: "OwnerGatewayStore");

            migrationBuilder.DropTable(
                name: "TenancyPayment");

            migrationBuilder.DropColumn(
                name: "FinalRentCreditMonth",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "DirectTerms",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "MerchantStore",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "AdvanceRefundDue",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "AdvanceRefundReceipt",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "LastMonthPrepaid",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "UtilitiesPosted",
                table: "Invoices");
        }
    }
}
