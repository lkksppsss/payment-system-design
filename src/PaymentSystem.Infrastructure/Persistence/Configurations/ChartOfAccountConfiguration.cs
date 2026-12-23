using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class ChartOfAccountConfiguration : IEntityTypeConfiguration<ChartOfAccount>
{
    public void Configure(EntityTypeBuilder<ChartOfAccount> entity)
    {
        entity.HasKey(a => a.Id);
        entity.Property(a => a.Id).HasMaxLength(100);
        entity.Property(a => a.Name).IsRequired();

        // 2026-09-15 補：這張表原本零筆種子資料，CapturePaymentHandler 打的
        // "psp-clearing-account"/"merchant-payable"/"platform-fee-revenue" 三個字串
        // 從來沒有對應的真實列存在——ADR-004 只講清楚 LedgerTransaction.SourceId 那個
        // 多型參照做不到真FK，沒提到 AccountId 這個本來就能做真FK的也一直沒做，屬遺漏補正
        // 不是新設計決策，比照「便宜」可逆成本，直接做最笨版本。
        entity.HasData(
            new ChartOfAccount { Id = "psp-clearing-account", Name = "PSP 清算帳戶", AccountType = AccountType.Asset },
            new ChartOfAccount { Id = "merchant-payable", Name = "商家應付帳款（可撥款）", AccountType = AccountType.Liability },
            new ChartOfAccount { Id = "merchant-reserve", Name = "商家準備金（暫扣）", AccountType = AccountType.Liability },
            new ChartOfAccount { Id = "platform-fee-revenue", Name = "平台手續費收入", AccountType = AccountType.Income },
            // 2026-09-17：PSP 跟我方收的處理費，Expense（成本），跟 platform-fee-revenue
            // （我方跟商家收的，Income／收入）分開記——訂價公式可以 cost-plus，但記帳要拆兩筆
            // 事實，理由同 Dispute Lost 手續費那次的坑（design/06-reconciliation.md）。
            // 只開科目，尚未接進任何 Handler 記帳（CapturePaymentHandler 還沒寫這筆分錄）。
            new ChartOfAccount { Id = "psp-processing-cost", Name = "PSP 處理費用", AccountType = AccountType.Expense },
            // 2026-10-28：跨境出款。每筆分錄各自帶幣別，所以不分 TWD／USD 科目（比照 psp-clearing-account）。
            // fx-position 在兩個幣別的殘留餘額＝匯兌損益（ADR-010）。見 design/09-cross-border-payout-diff.md。
            new ChartOfAccount { Id = "bank-account", Name = "銀行帳戶（來源幣別本地帳戶＋目標幣別預置海外帳戶）", AccountType = AccountType.Asset },
            new ChartOfAccount { Id = "customer-funds-liability", Name = "客戶資金負債（跨境代轉）", AccountType = AccountType.Liability },
            new ChartOfAccount { Id = "funds-in-transit", Name = "在途款項", AccountType = AccountType.Asset },
            new ChartOfAccount { Id = "fx-position", Name = "換匯部位", AccountType = AccountType.Equity },
            // 2026-11-03：退匯手續費（銀行扣的）。平台先墊記在這裡，歸客戶承擔時再沖掉，見 CrossBorderLedger.ReturnFee。
            new ChartOfAccount { Id = "bank-return-fee-expense", Name = "退匯手續費用", AccountType = AccountType.Expense }
        );
    }
}
