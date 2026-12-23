using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace PaymentSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrossBorderTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CrossBorderTransfers",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PublicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BankReference = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Mode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SourceCurrency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    TargetCurrency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    Rate = table.Column<decimal>(type: "decimal(18,8)", precision: 18, scale: 8, nullable: false),
                    QuoteExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    TargetAmountMinorUnit = table.Column<long>(type: "bigint", nullable: false),
                    RequiredSourceMinorUnit = table.Column<long>(type: "bigint", nullable: false),
                    ReceivedSourceMinorUnit = table.Column<long>(type: "bigint", nullable: false),
                    ToleranceMinorUnit = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ReturnCount = table.Column<int>(type: "int", nullable: false),
                    LastReturnReason = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    LastReturnFeeBearer = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    HoldReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    NeedsManualReview = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrossBorderTransfers", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "ChartOfAccounts",
                columns: new[] { "Id", "AccountType", "Name" },
                values: new object[,]
                {
                    { "bank-account", 0, "銀行帳戶（來源幣別本地帳戶＋目標幣別預置海外帳戶）" },
                    { "customer-funds-liability", 1, "客戶資金負債（跨境代轉）" },
                    { "funds-in-transit", 0, "在途款項" },
                    { "fx-position", 2, "換匯部位" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_CrossBorderTransfers_BankReference",
                table: "CrossBorderTransfers",
                column: "BankReference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CrossBorderTransfers_PublicId",
                table: "CrossBorderTransfers",
                column: "PublicId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CrossBorderTransfers");

            migrationBuilder.DeleteData(
                table: "ChartOfAccounts",
                keyColumn: "Id",
                keyValue: "bank-account");

            migrationBuilder.DeleteData(
                table: "ChartOfAccounts",
                keyColumn: "Id",
                keyValue: "customer-funds-liability");

            migrationBuilder.DeleteData(
                table: "ChartOfAccounts",
                keyColumn: "Id",
                keyValue: "funds-in-transit");

            migrationBuilder.DeleteData(
                table: "ChartOfAccounts",
                keyColumn: "Id",
                keyValue: "fx-position");
        }
    }
}
