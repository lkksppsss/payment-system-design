using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> entity)
    {
        entity.HasKey(p => p.Id);
        entity.Property(p => p.Id).ValueGeneratedOnAdd(); // bigint IDENTITY

        // 對外識別：唯一索引（對外查詢走 PublicId → 取內部 Id，見 design/07-id-strategy-and-single-node.md）。
        entity.HasIndex(p => p.PublicId).IsUnique();

        // 這筆付款屬於哪個商家（見 Merchant 類別註解的翻案理由）。
        entity.Property(p => p.MerchantId).IsRequired();
        entity.HasIndex(p => p.MerchantId);
        entity.HasOne<Merchant>()
            .WithMany()
            .HasForeignKey(p => p.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);

        // Money 是領域層的運算型別，持久化仍展開成兩個純量欄位（金額 + 幣別）。
        // 取捨：避開 EF complex type 的映射複雜度與 schema 變動，代價是資料庫層看不出
        // 這兩欄是一體的——一致性由「建構子只收 Money」在領域層保證。
        entity.Property(p => p.AmountMinorUnit);
        entity.Property(p => p.FeeAmountMinorUnit);
        entity.Property(p => p.Currency).IsRequired().HasMaxLength(3);
        entity.Property(p => p.Status)
            .HasConversion<string>()
            .HasMaxLength(20);
        entity.Property(p => p.HoldReason).HasMaxLength(500);

        // 對帳 join key（design/06-reconciliation.md）。PSP 核發的參考號本身天生唯一，
        // UNIQUE 在 DB 層守住這個假設——不是對帳邏輯需要，是資料完整性本身就該擋。
        entity.Property(p => p.PspTransactionId).IsRequired().HasMaxLength(100);
        entity.HasIndex(p => p.PspTransactionId).IsUnique();

        // 對帳分桶（2026-10-21，design/07-reconciliation-scale.md）：批次按 (PspBucket, CapturedAt)
        // 一桶一桶撈，不載入整天全部交易。
        entity.Property(p => p.PspBucket);
        entity.HasIndex(p => new { p.PspBucket, p.CapturedAt });

        // 樂觀並發權杖（2026-09-14）：見 design/04-concurrent-capture-protection.md。
        entity.Property(p => p.RowVersion).IsRowVersion();
    }
}
