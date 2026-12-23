using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class LedgerTransactionConfiguration : IEntityTypeConfiguration<LedgerTransaction>
{
    public void Configure(EntityTypeBuilder<LedgerTransaction> entity)
    {
        entity.HasKey(t => t.Id);
        entity.Property(t => t.Id).ValueGeneratedOnAdd(); // bigint IDENTITY（內部表，不建 PublicId）
        entity.Property(t => t.SourceType).IsRequired().HasMaxLength(50);
        entity.Property(t => t.CreatedAt);
        entity.HasIndex(t => new { t.SourceType, t.SourceId });

        // 聚合關係（2026-09-11）：分錄是 LedgerTransaction 的子物件，經由私有欄位 _entries 存取。
        // 2026-10-21 ID 遷移：TransactionId 由 EF 依這條導覽在 SaveChanges 時回填（DB 產生 Id 後，
        // 建構時拿不到交易 Id，所以 LedgerTransaction.Create 不再指派 TransactionId）。
        // 真正的外鍵約束在這裡才建立起來——重整前只有 index、沒有 FK，資料庫層攔不住孤兒分錄。
        entity.HasMany(t => t.Entries)
            .WithOne()
            .HasForeignKey(e => e.TransactionId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.Navigation(t => t.Entries)
            .HasField("_entries")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
