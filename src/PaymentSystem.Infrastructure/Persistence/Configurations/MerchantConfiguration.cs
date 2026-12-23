using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Merchants;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class MerchantConfiguration : IEntityTypeConfiguration<Merchant>
{
    public void Configure(EntityTypeBuilder<Merchant> entity)
    {
        entity.HasKey(m => m.Id);
        entity.Property(m => m.Id).ValueGeneratedOnAdd(); // bigint IDENTITY

        // 對外識別：唯一索引（對外查詢走 PublicId → 取內部 Id，見 design/07-id-strategy-and-single-node.md）。
        entity.HasIndex(m => m.PublicId).IsUnique();
        entity.Property(m => m.Name).IsRequired().HasMaxLength(200);
        entity.Property(m => m.PayoutsBlockedReason).HasMaxLength(500);
    }
}
