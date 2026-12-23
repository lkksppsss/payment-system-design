using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Notifications;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class MerchantNotificationConfiguration : IEntityTypeConfiguration<MerchantNotification>
{
    public void Configure(EntityTypeBuilder<MerchantNotification> entity)
    {
        entity.HasKey(n => n.Id);
        entity.Property(n => n.Id).ValueGeneratedOnAdd(); // bigint IDENTITY（內部表，不建 PublicId）
        entity.Property(n => n.Type).HasConversion<string>().HasMaxLength(40);
        entity.Property(n => n.Status).HasConversion<string>().HasMaxLength(20);

        // 同一筆付款同一種通知只記一筆：PSP 用不同 event ID 重送同一件事時兜底。
        entity.HasIndex(n => new { n.PaymentId, n.Type }).IsUnique();
    }
}
