using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Merchants;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class LedgerEntryConfiguration : IEntityTypeConfiguration<LedgerEntry>
{
    public void Configure(EntityTypeBuilder<LedgerEntry> entity)
    {
        entity.HasKey(e => e.Id);
        entity.Property(e => e.Id).ValueGeneratedOnAdd(); // bigint IDENTITY（內部表，不建 PublicId）
        entity.Property(e => e.AccountId).IsRequired().HasMaxLength(100);
        entity.Property(e => e.Direction).HasConversion<string>().HasMaxLength(10);
        entity.Property(e => e.AmountMinorUnit);

        // 2026-09-11 新增：借貸相等的不變量是「每個幣別各自平衡」，沒有幣別就無法分組。
        entity.Property(e => e.Currency).IsRequired().HasMaxLength(3);

        entity.HasIndex(e => e.TransactionId);
        entity.HasIndex(e => e.PaymentId);
        entity.HasIndex(e => e.AccountId);

        // 子帳維度，選填（見 LedgerEntry.MerchantId 類別內註解）。
        // 複合索引直接支援 GetAccountBalanceAsync 的查詢形狀
        // （WHERE AccountId=? AND MerchantId=? AND Currency=?），這正是×100量級演練
        // 揪出來的查詢熱點——當初沒有這個維度，這條查詢連篩選條件都下不了。
        entity.HasIndex(e => new { e.AccountId, e.MerchantId, e.Currency });

        entity.HasOne<Merchant>()
            .WithMany()
            .HasForeignKey(e => e.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);

        // 2026-09-15 補：AccountId 原本只是裸字串，沒有任何機制擋住打錯科目代碼
        // （跟 SourceId 那種故意選擇放棄的多型 FK 不同，這個本來就能做成真 FK）。
        entity.HasOne<ChartOfAccount>()
            .WithMany()
            .HasForeignKey(e => e.AccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
