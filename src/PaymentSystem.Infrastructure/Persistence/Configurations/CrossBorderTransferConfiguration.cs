using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.CrossBorder;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class CrossBorderTransferConfiguration : IEntityTypeConfiguration<CrossBorderTransfer>
{
    public void Configure(EntityTypeBuilder<CrossBorderTransfer> entity)
    {
        entity.HasKey(t => t.Id);
        entity.Property(t => t.Id).ValueGeneratedOnAdd(); // bigint IDENTITY

        entity.HasIndex(t => t.PublicId).IsUnique();

        // 送銀行的穩定參考編號：唯一，入帳匹配與銀行端去重都靠它。
        entity.Property(t => t.BankReference).IsRequired().HasMaxLength(64);
        entity.HasIndex(t => t.BankReference).IsUnique();

        entity.Property(t => t.Mode).HasConversion<string>().HasMaxLength(20);
        entity.Property(t => t.Status).HasConversion<string>().HasMaxLength(20);
        entity.Property(t => t.SourceCurrency).IsRequired().HasMaxLength(3);
        entity.Property(t => t.TargetCurrency).IsRequired().HasMaxLength(3);
        entity.Property(t => t.Rate).HasPrecision(18, 8);
        entity.Property(t => t.LastReturnReason).HasConversion<string>().HasMaxLength(40);
        entity.Property(t => t.LastReturnFeeBearer).HasConversion<string>().HasMaxLength(20);
        entity.Property(t => t.HoldReason).HasMaxLength(200);
        entity.Property(t => t.RowVersion).IsRowVersion();

        // 衍生值，不入庫。
        entity.Ignore(t => t.Target);
        entity.Ignore(t => t.Received);
        entity.Ignore(t => t.Shortfall);
    }
}
