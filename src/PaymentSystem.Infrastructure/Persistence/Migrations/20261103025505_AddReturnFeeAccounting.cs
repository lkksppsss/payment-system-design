using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReturnFeeAccounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastReturnFeeChargedSourceMinorUnit",
                table: "CrossBorderTransfers",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "LastReturnFeeTargetMinorUnit",
                table: "CrossBorderTransfers",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "ReturnFeeChargedSourceMinorUnit",
                table: "CrossBorderTransfers",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.InsertData(
                table: "ChartOfAccounts",
                columns: new[] { "Id", "AccountType", "Name" },
                values: new object[] { "bank-return-fee-expense", 4, "退匯手續費用" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "ChartOfAccounts",
                keyColumn: "Id",
                keyValue: "bank-return-fee-expense");

            migrationBuilder.DropColumn(
                name: "LastReturnFeeChargedSourceMinorUnit",
                table: "CrossBorderTransfers");

            migrationBuilder.DropColumn(
                name: "LastReturnFeeTargetMinorUnit",
                table: "CrossBorderTransfers");

            migrationBuilder.DropColumn(
                name: "ReturnFeeChargedSourceMinorUnit",
                table: "CrossBorderTransfers");
        }
    }
}
