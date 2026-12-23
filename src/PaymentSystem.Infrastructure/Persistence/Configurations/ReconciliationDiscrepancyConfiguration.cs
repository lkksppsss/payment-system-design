using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class ReconciliationDiscrepancyConfiguration : IEntityTypeConfiguration<ReconciliationDiscrepancy>
{
    public void Configure(EntityTypeBuilder<ReconciliationDiscrepancy> entity)
    {
        entity.HasKey(d => d.Id);
        entity.Property(d => d.Id).ValueGeneratedOnAdd(); // bigint IDENTITY（內部表，不建 PublicId）
        entity.Property(d => d.PspTransactionId).IsRequired().HasMaxLength(100);
        entity.Property(d => d.Type).HasConversion<string>().HasMaxLength(20);
        entity.Property(d => d.Currency).IsRequired().HasMaxLength(3);
        entity.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(d => d.ResolutionNotes).HasMaxLength(2000);

        // 批次重跑防重複寫入的 UNIQUE 鍵（design/06-reconciliation.md 第4欄）——
        // 同一筆交易在同一批次日期只會有一筆同類型的差異記錄，跟冪等鍵＋DB UNIQUE constraint 同一套機制。
        entity.HasIndex(d => new { d.PspTransactionId, d.Type, d.ReconciliationBatchDate }).IsUnique();
    }
}
