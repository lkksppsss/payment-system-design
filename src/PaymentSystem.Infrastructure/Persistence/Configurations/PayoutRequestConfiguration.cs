using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class PayoutRequestConfiguration : IEntityTypeConfiguration<PayoutRequest>
{
    public void Configure(EntityTypeBuilder<PayoutRequest> entity)
    {
        entity.HasKey(p => p.Id);
        entity.Property(p => p.Id).ValueGeneratedOnAdd(); // bigint IDENTITY

        // 對外識別：唯一索引（對外查詢走 PublicId → 取內部 Id，見 design/07-id-strategy-and-single-node.md）。
        entity.HasIndex(p => p.PublicId).IsUnique();

        // 要撥給哪個商家。
        entity.Property(p => p.MerchantId).IsRequired();
        entity.HasIndex(p => p.MerchantId);
        entity.HasOne<Merchant>()
            .WithMany()
            .HasForeignKey(p => p.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.Property(p => p.AmountMinorUnit);
        entity.Property(p => p.Currency).IsRequired().HasMaxLength(3);
        entity.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(p => p.RowVersion).IsRowVersion();
    }
}
