using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

/// <summary>
/// 一個商家、一個幣別一列（商家隔離）——沒有種子資料，第一次撥款請求時由
/// EfPayoutReservationRepository 建立。複合主鍵取代原本的固定 SingletonId，
/// 順手修掉「不分幣別共用同一個 Id」的潛在衝突（見 PayoutReservation 類別註解）。
/// </summary>
public class PayoutReservationConfiguration : IEntityTypeConfiguration<PayoutReservation>
{
    public void Configure(EntityTypeBuilder<PayoutReservation> entity)
    {
        entity.HasKey(p => new { p.MerchantId, p.Currency });
        entity.Property(p => p.Currency).HasMaxLength(3);
        entity.Property(p => p.ReservedAmountMinorUnit);
        entity.Property(p => p.RowVersion).IsRowVersion();

        entity.HasOne<Merchant>()
            .WithMany()
            .HasForeignKey(p => p.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
