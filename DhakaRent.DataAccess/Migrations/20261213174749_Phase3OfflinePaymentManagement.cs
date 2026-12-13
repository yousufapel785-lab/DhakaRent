using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class Phase3OfflinePaymentManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OfflineMethod",
                table: "Payments",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "OfflineReceivedOn",
                table: "Payments",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TenantAcknowledgedUtc",
                table: "Payments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OfflineDepositAcknowledgedUtc",
                table: "Leases",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DepositPayments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    LeaseAgreementId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Method = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    TenantAcknowledgedUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DepositPayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DepositPayments_Leases_LeaseAgreementId",
                        column: x => x.LeaseAgreementId,
                        principalTable: "Leases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DepositPayments_LeaseAgreementId_Reference",
                table: "DepositPayments",
                columns: new[] { "LeaseAgreementId", "Reference" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DepositPayments");

            migrationBuilder.DropColumn(
                name: "OfflineMethod",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "OfflineReceivedOn",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "TenantAcknowledgedUtc",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "OfflineDepositAcknowledgedUtc",
                table: "Leases");
        }
    }
}
