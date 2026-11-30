using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DhakaRent.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class SslCommerzSubscriptionCheckout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey("FK_AccountingPayment_BillingRecipient_RecipientId", "AccountingPayment");
            migrationBuilder.DropIndex("IX_AccountingPayment_RecipientId", "AccountingPayment");

            migrationBuilder.AlterColumn<string>(
                name: "TransactionId",
                table: "AccountingPayment",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(10)",
                oldMaxLength: 10);

            migrationBuilder.AlterColumn<int>(
                name: "RecipientId",
                table: "AccountingPayment",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.CreateIndex("IX_AccountingPayment_RecipientId", "AccountingPayment", "RecipientId");
            migrationBuilder.AddForeignKey("FK_AccountingPayment_BillingRecipient_RecipientId", "AccountingPayment",
                "RecipientId", "BillingRecipient", principalColumn: "Id", onDelete: ReferentialAction.Restrict);


            migrationBuilder.AddColumn<string>(
                name: "CheckoutUrl",
                table: "AccountingPayment",
                type: "nvarchar(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "GatewaySandbox",
                table: "AccountingPayment",
                type: "bit",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM AccountingPayment WHERE GatewaySandbox IS NOT NULL) THROW 50001, 'The previous schema cannot represent gateway payment history.', 1;");
            migrationBuilder.DropForeignKey("FK_AccountingPayment_BillingRecipient_RecipientId", "AccountingPayment");
            migrationBuilder.DropIndex("IX_AccountingPayment_RecipientId", "AccountingPayment");

            migrationBuilder.DropColumn(
                name: "CheckoutUrl",
                table: "AccountingPayment");

            migrationBuilder.DropColumn(
                name: "GatewaySandbox",
                table: "AccountingPayment");

            migrationBuilder.AlterColumn<string>(
                name: "TransactionId",
                table: "AccountingPayment",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(30)",
                oldMaxLength: 30);

            migrationBuilder.AlterColumn<int>(
                name: "RecipientId",
                table: "AccountingPayment",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.CreateIndex("IX_AccountingPayment_RecipientId", "AccountingPayment", "RecipientId");
            migrationBuilder.AddForeignKey("FK_AccountingPayment_BillingRecipient_RecipientId", "AccountingPayment",
                "RecipientId", "BillingRecipient", principalColumn: "Id", onDelete: ReferentialAction.Restrict);

        }
    }
}
