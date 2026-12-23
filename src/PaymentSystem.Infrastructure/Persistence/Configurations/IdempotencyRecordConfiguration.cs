using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> entity)
    {
        // MerchantId、Operation、Key 為複合主鍵——**插入衝突就是原子佔位機制本身**（等同 Redis SETNX 回 false）。
        entity.HasKey(r => new { r.MerchantId, r.Operation, r.Key }).HasName("PK_IdempotencyRecords_Scope");
        entity.Property(r => r.Operation).HasMaxLength(40).UseCollation("Latin1_General_100_BIN2");
        entity.Property(r => r.Key).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");

        entity.Property(r => r.RequestHash).IsRequired().HasMaxLength(64);
        entity.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(r => r.ResponseBody);
        entity.Property(r => r.CreatedAt);
        entity.Property(r => r.ExpiresAt);

        // 清理過期記錄的批次會用到（TTL 到期後同一個 key 可重用）。
        entity.HasIndex(r => r.ExpiresAt);

        // 樂觀並發權杖（2026-09-14）：見 design/04-idempotency-expiry-cleanup.md。
        entity.Property(r => r.RowVersion).IsRowVersion();
    }
}
