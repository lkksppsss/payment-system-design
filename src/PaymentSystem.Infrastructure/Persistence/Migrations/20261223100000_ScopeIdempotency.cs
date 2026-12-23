using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentSystem.Infrastructure.Persistence.Migrations;

public partial class ScopeIdempotency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // 原表內容完整保留；無法由 hash 推回商家或操作。舊 key 待人工核對。
        migrationBuilder.RenameTable("IdempotencyRecords", newName: "LegacyIdempotencyRecords");
        // 保留舊資料，只有經人工核對的 key 可解除隔離。
        migrationBuilder.Sql("ALTER TABLE dbo.LegacyIdempotencyRecords ADD ReviewedAt datetimeoffset NULL");
        migrationBuilder.CreateTable(
            name: "IdempotencyRecords",
            columns: table => new
            {
                MerchantId = table.Column<long>(type: "bigint", nullable: false),
                Operation = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false, collation: "Latin1_General_100_BIN2"),
                Key = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                RequestHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                ResponseBody = table.Column<string>(type: "nvarchar(max)", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_IdempotencyRecords_Scope", x => new { x.MerchantId, x.Operation, x.Key }));
        migrationBuilder.CreateIndex("IX_IdempotencyRecords_ExpiresAt", "IdempotencyRecords", "ExpiresAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("THROW 51000, 'Restore the verified pre-upgrade backup and reconcile subsequent activity before rollback.', 1;");
    }
}
