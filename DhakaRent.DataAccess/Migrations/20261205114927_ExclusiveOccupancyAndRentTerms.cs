using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class ExclusiveOccupancyAndRentTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Leases_TenantId",
                table: "Leases");

            migrationBuilder.AddColumn<bool>(
                name: "LateFeeAgreed",
                table: "RentalBooking",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsSandbox",
                table: "Leases",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "RequestedMoveOut",
                table: "Leases",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Leases_TenantId_EndDate",
                table: "Leases",
                columns: new[] { "TenantId", "EndDate" });

            // Earlier sandbox handovers released inventory. Hold these units until their owner reconciles the receipts.
            migrationBuilder.Sql("""
                UPDATE u SET [OccupancyStatus] = 2
                FROM [RentalUnits] u
                WHERE u.[OccupancyStatus] = 1 AND EXISTS (
                    SELECT 1 FROM [RentalBooking] b WHERE b.[UnitId] = u.[Id] AND b.[Sandbox] = 1
                    AND b.[PaidUtc] IS NOT NULL AND b.[LeaseId] IS NULL AND b.[SandboxMoveOut] IS NULL
                    AND b.[TenantConfirmed] = 1 AND b.[OwnerConfirmed] = 1 AND b.[Stage] IN (8,10));
                """);

            // Check activation transitions only, so owners can still end pre-existing overlapping records.
            migrationBuilder.Sql("""
                EXEC(N'CREATE OR ALTER TRIGGER [dbo].[TR_Leases_OneCurrentHome] ON [dbo].[Leases]
                AFTER INSERT, UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1 FROM inserted i
                        LEFT JOIN deleted d ON d.Id = i.Id
                        JOIN dbo.Leases other WITH (UPDLOCK, HOLDLOCK) ON other.TenantId = i.TenantId
                            AND other.Id <> i.Id AND other.EndDate IS NULL AND other.AwaitingHandover = 0
                        WHERE i.EndDate IS NULL AND i.AwaitingHandover = 0 AND
                            (d.Id IS NULL OR d.EndDate IS NOT NULL OR d.AwaitingHandover = 1 OR d.TenantId <> i.TenantId))
                        THROW 50001, ''This tenant already occupies another home.'', 1;
                END');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Leases] WHERE [IsSandbox] = 1 OR [RequestedMoveOut] IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM [RentalBooking] WHERE [LateFeeAgreed] = 1 OR [Stage] = 11)
                    THROW 50001, 'Restore a backup before removing occupancy and signed billing terms.', 1;
                DROP TRIGGER IF EXISTS [dbo].[TR_Leases_OneCurrentHome];
                """);
            migrationBuilder.DropIndex(
                name: "IX_Leases_TenantId_EndDate",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "LateFeeAgreed",
                table: "RentalBooking");

            migrationBuilder.DropColumn(
                name: "IsSandbox",
                table: "Leases");

            migrationBuilder.DropColumn(
                name: "RequestedMoveOut",
                table: "Leases");

            migrationBuilder.CreateIndex(
                name: "IX_Leases_TenantId",
                table: "Leases",
                column: "TenantId");
        }
    }
}
