using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> entity)
    {
        entity.HasKey(m => m.Id);
        entity.Property(m => m.Id).ValueGeneratedOnAdd(); // bigint IDENTITY：同時是商家拉取介面的游標
        entity.Property(m => m.EventType).IsRequired().HasMaxLength(100);
        entity.Property(m => m.Payload).IsRequired(); // nvarchar(max)
        entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(m => m.LastError).HasMaxLength(500);
        entity.Property(m => m.DeadReason).HasMaxLength(500);
        entity.Property(m => m.RowVersion).IsRowVersion();

        // 對外穩定識別，商家去重用。
        entity.HasIndex(m => m.EventId).IsUnique();

        // 搬運程序撈「到時間的待送事件」。
        entity.HasIndex(m => new { m.Status, m.NextAttemptAt });

        // 商家拉取介面：某商家某個 Id 之後的所有事件。
        entity.HasIndex(m => new { m.MerchantId, m.Id });

        entity.HasOne<Merchant>()
            .WithMany()
            .HasForeignKey(m => m.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
