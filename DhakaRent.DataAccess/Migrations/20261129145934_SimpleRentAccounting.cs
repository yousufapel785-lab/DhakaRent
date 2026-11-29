using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class SimpleRentAccounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "AccessFrom",
                table: "OwnerSubscription",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "AccessThrough",
                table: "OwnerSubscription",
                type: "date",
                nullable: true);

            // Carry over existing trial days and confirmed legacy calendar-month coverage.
            // Dynamic SQL also resolves the newly added columns in idempotent SSMS scripts.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE s SET AccessFrom = CAST(DATEADD(hour, 6, SYSUTCDATETIME()) AS date),
                                    AccessThrough = coverage.LastDay
                    FROM OwnerSubscription s
                    OUTER APPLY (SELECT MAX(EOMONTH(m.Month)) AS PaidThrough
                                 FROM SubscriptionMonth m WHERE m.OwnerId = s.OwnerId AND m.ConfirmedUtc IS NOT NULL) paid
                    CROSS APPLY (SELECT MAX(d) AS LastDay FROM (VALUES(s.TrialThrough), (paid.PaidThrough)) dates(d)) coverage
                    WHERE coverage.LastDay >= CAST(DATEADD(hour, 6, SYSUTCDATETIME()) AS date)');
                """);

            migrationBuilder.CreateTable(
                name: "BillingRecipient",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Number = table.Column<string>(type: "nvarchar(11)", maxLength: 11, nullable: false),
                    SetBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    SetUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingRecipient", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AccountingPayment",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OwnerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    RecipientId = table.Column<int>(type: "int", nullable: false),
                    TransactionId = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Amount = table.Column<int>(type: "int", nullable: false),
                    SubmittedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ReviewedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ReviewedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: true),
                    PeriodEnd = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountingPayment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AccountingPayment_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AccountingPayment_BillingRecipient_RecipientId",
                        column: x => x.RecipientId,
                        principalTable: "BillingRecipient",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountingPayment_OwnerId",
                table: "AccountingPayment",
                column: "OwnerId",
                unique: true,
                filter: "[Status] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingPayment_RecipientId",
                table: "AccountingPayment",
                column: "RecipientId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingPayment_TransactionId",
                table: "AccountingPayment",
                column: "TransactionId",
                unique: true,
                filter: "[Status] <> 2");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountingPayment");

            migrationBuilder.DropTable(
                name: "BillingRecipient");

            migrationBuilder.DropColumn(
                name: "AccessFrom",
                table: "OwnerSubscription");

            migrationBuilder.DropColumn(
                name: "AccessThrough",
                table: "OwnerSubscription");
        }
    }
}
