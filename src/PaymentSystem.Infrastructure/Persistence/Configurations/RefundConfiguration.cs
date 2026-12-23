using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Refunds;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class RefundConfiguration : IEntityTypeConfiguration<Refund>
{
    public void Configure(EntityTypeBuilder<Refund> entity)
    {
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).ValueGeneratedOnAdd(); // bigint IDENTITY

        // 對外識別：唯一索引（對外查詢走 PublicId → 取內部 Id，見 design/07-id-strategy-and-single-node.md）。
        entity.HasIndex(r => r.PublicId).IsUnique();
        entity.Property(r => r.PaymentId).IsRequired();
        entity.Property(r => r.AmountMinorUnit);
        entity.Property(r => r.Currency).IsRequired().HasMaxLength(3);
        entity.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(r => r.RowVersion).IsRowVersion();

        // 一對多（一筆Payment可以分批多次部分退）——不是UNIQUE，跟Dispute不同。
        entity.HasIndex(r => r.PaymentId);
    }
}
