using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Reserves;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class ReserveHoldConfiguration : IEntityTypeConfiguration<ReserveHold>
{
    public void Configure(EntityTypeBuilder<ReserveHold> entity)
    {
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).ValueGeneratedOnAdd(); // bigint IDENTITY（內部表，不建 PublicId）
        entity.Property(r => r.PaymentId).IsRequired();
        entity.Property(r => r.AmountMinorUnit);
        entity.Property(r => r.Currency).IsRequired().HasMaxLength(3);
        entity.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        entity.HasIndex(r => r.PaymentId);

        // 排程只挑「已過期還Held」的那幾筆去釋放，這個index是為了那個查詢。
        entity.HasIndex(r => r.ReleaseDate);
    }
}
