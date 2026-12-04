using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class CombinedMoveInBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CombinedMoveIn",
                table: "RentalBooking",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "Electricity",
                table: "RentalBooking",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "Gas",
                table: "RentalBooking",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "Service",
                table: "RentalBooking",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "Water",
                table: "RentalBooking",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            // Keep amounts/references immutable once a hosted checkout has been opened.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE [RentalBooking] SET [CombinedMoveIn] = 1, [Advance] = 2 * [MonthlyRent]
                       WHERE [DirectTerms] = 1 AND [Stage] IN (0,1,2) AND [Sandbox] IS NULL AND [PaidUtc] IS NULL');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [RentalBooking] WHERE [CombinedMoveIn] = 1)
                    THROW 50001, 'Restore a backup before rolling back combined move-in terms.', 1;
                """);

            migrationBuilder.DropColumn(
                name: "CombinedMoveIn",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "Electricity",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "Gas",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "Service",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "Water",
                table: "RentalBooking");
        }
    }
}
