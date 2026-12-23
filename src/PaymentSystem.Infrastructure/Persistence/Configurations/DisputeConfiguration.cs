using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Disputes;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class DisputeConfiguration : IEntityTypeConfiguration<Dispute>
{
    public void Configure(EntityTypeBuilder<Dispute> entity)
    {
        entity.HasKey(d => d.Id);
        entity.Property(d => d.Id).ValueGeneratedOnAdd(); // bigint IDENTITY

        // 對外識別：唯一索引（對外查詢走 PublicId → 取內部 Id，見 design/07-id-strategy-and-single-node.md）。
        entity.HasIndex(d => d.PublicId).IsUnique();
        entity.Property(d => d.PaymentId).IsRequired();
        entity.Property(d => d.AmountMinorUnit);
        entity.Property(d => d.FeeAmountMinorUnit);
        entity.Property(d => d.Currency).IsRequired().HasMaxLength(3);
        entity.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(d => d.RowVersion).IsRowVersion();

        // design/05-dispute-chargeback.md：一筆Payment最多一個Dispute，UNIQUE擋在DB層——
        // 不用像「Payment存dispute_id」那樣insert+update兩張表協調才能保持一致。
        entity.HasIndex(d => d.PaymentId).IsUnique();
    }
}
