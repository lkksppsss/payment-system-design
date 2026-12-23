using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class ReconciliationBucketRunConfiguration : IEntityTypeConfiguration<ReconciliationBucketRun>
{
    public void Configure(EntityTypeBuilder<ReconciliationBucketRun> entity)
    {
        // 複合主鍵同時是「認領」的互斥機制（design/07-reconciliation-scale.md）：
        // 兩個 worker 同時插入同一個 (BatchDate, BucketNo)，只有一個成功。
        entity.HasKey(r => new { r.BatchDate, r.BucketNo });
        entity.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(r => r.RowVersion).IsRowVersion();
    }
}
