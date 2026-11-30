using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class OnlineRentalBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSuspended",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "AccountModeration",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    AdminId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Blocked = table.Column<bool>(type: "bit", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountModeration", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RentalBooking",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PropertyId = table.Column<int>(type: "int", nullable: false),
                    UnitId = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    OwnerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ListingTitle = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    MonthlyRent = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Advance = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Occupants = table.Column<int>(type: "int", nullable: false),
                    MoveIn = table.Column<DateOnly>(type: "date", nullable: false),
                    ListingVersion = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Stage = table.Column<int>(type: "int", nullable: false),
                    HoldsUnit = table.Column<bool>(type: "bit", nullable: false),
                    Revision = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Sandbox = table.Column<bool>(type: "bit", nullable: true),
                    CheckoutUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    PaidUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TenantConfirmed = table.Column<bool>(type: "bit", nullable: false),
                    OwnerConfirmed = table.Column<bool>(type: "bit", nullable: false),
                    LeaseId = table.Column<int>(type: "int", nullable: true),
                    SettlementReference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RentalBooking", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RentalBooking_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RentalBooking_AspNetUsers_TenantId",
                        column: x => x.TenantId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RentalBooking_Leases_LeaseId",
                        column: x => x.LeaseId,
                        principalTable: "Leases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RentalBooking_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RentalBooking_RentalUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "RentalUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BookingEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RentalBookingId = table.Column<int>(type: "int", nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingEvent", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BookingEvent_RentalBooking_RentalBookingId",
                        column: x => x.RentalBookingId,
                        principalTable: "RentalBooking",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountModeration_UserId_OccurredUtc",
                table: "AccountModeration",
                columns: new[] { "UserId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BookingEvent_RentalBookingId",
                table: "BookingEvent",
                column: "RentalBookingId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_LeaseId",
                table: "RentalBooking",
                column: "LeaseId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_OwnerId",
                table: "RentalBooking",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_PropertyId",
                table: "RentalBooking",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_Reference",
                table: "RentalBooking",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_SettlementReference",
                table: "RentalBooking",
                column: "SettlementReference",
                unique: true,
                filter: "[SettlementReference] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_TenantId",
                table: "RentalBooking",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_UnitId",
                table: "RentalBooking",
                column: "UnitId",
                unique: true,
                filter: "[HoldsUnit] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_RentalBooking_UnitId_TenantId",
                table: "RentalBooking",
                columns: new[] { "UnitId", "TenantId" },
                unique: true,
                filter: "[Stage] IN (0,1,2,3,4)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM RentalBooking) OR EXISTS (SELECT 1 FROM AccountModeration) THROW 50001, 'Restore from backup to roll back a database with booking or moderation history.', 1;");
            migrationBuilder.DropTable(
                name: "AccountModeration");

            migrationBuilder.DropTable(
                name: "BookingEvent");

            migrationBuilder.DropTable(
                name: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "IsSuspended",
                table: "AspNetUsers");
        }
    }
}
