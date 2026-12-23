using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Tests.Domain.Ledger;

/// <summary>
/// 2026-09-11 決策：借貸相等擋在**型別層**，不是應用層。
/// 理由是應用層檢查漏得掉——對帳調整、資料修補腳本、營運後台都不會經過 CapturePaymentHandler。
/// 這些測試驗證「不平的帳根本造不出物件」。
/// </summary>
public class LedgerTransactionTests
{
    private static Money Twd(long amount) => new(amount, "TWD");

    [Fact]
    public void Create_BalancedThreeEntries_Succeeds()
    {
        // ADR-004 的手續費模型就是三筆，不是「借貸各一筆」。
        var transaction = LedgerTransaction.Create("Payment", 1,
        [
            LedgerEntry.Debit("psp-clearing-account", Twd(100)),
            LedgerEntry.Credit("merchant-payable", Twd(97)),
            LedgerEntry.Credit("platform-fee-revenue", Twd(3)),
        ]);

        Assert.Equal(3, transaction.Entries.Count);
        // 2026-10-21 ID 遷移：Id 由 DB 產生（存檔前為 0），Create 不再指派分錄的 TransactionId，
        // 改由 EF 依 Entries 導覽在 SaveChanges 時回填（記憶體道具的模擬見下方測試）。
        Assert.Equal(0, transaction.Id);
    }

    [Fact]
    public void Create_Unbalanced_Throws()
    {
        // 97 + 3.5 這種算錯的情況，重整前 AddEntries 會照寫進資料庫。
        var ex = Assert.Throws<UnbalancedLedgerTransactionException>(() =>
            LedgerTransaction.Create("Payment", 1,
            [
                LedgerEntry.Debit("psp-clearing-account", Twd(100)),
                LedgerEntry.Credit("merchant-payable", Twd(97)),
            ]));

        Assert.Contains("TWD", ex.Message);
    }

    [Fact]
    public void Create_SingleEntry_Throws()
    {
        Assert.Throws<UnbalancedLedgerTransactionException>(() =>
            LedgerTransaction.Create("Payment", 1,
            [
                LedgerEntry.Debit("psp-clearing-account", Twd(100)),
            ]));
    }

    [Fact]
    public void Create_EachCurrencyBalancedSeparately_Succeeds()
    {
        // 換匯：USD 這邊自己平、TWD 這邊自己平，中間靠一對 fx-position 科目接起來。
        // 殘留在 fx-position 的餘額就是匯兌損益——匯差不是算出來的，是記出來的。
        var transaction = LedgerTransaction.Create("Payment", 1,
        [
            LedgerEntry.Debit("usd-clearing", new Money(100, "USD")),
            LedgerEntry.Credit("usd-fx-position", new Money(100, "USD")),
            LedgerEntry.Debit("twd-fx-position", new Money(3200, "TWD")),
            LedgerEntry.Credit("merchant-payable", new Money(3200, "TWD")),
        ]);

        Assert.Equal(4, transaction.Entries.Count);
    }

    [Fact]
    public void Create_CrossCurrencyDoesNotCompensate_Throws()
    {
        // 這是「每個幣別各自平衡」與「全域加總平衡」的分野：
        // 借方 USD 100、貸方 TWD 100，數字加起來剛好相等，但兩個幣別各自都不平。
        Assert.Throws<UnbalancedLedgerTransactionException>(() =>
            LedgerTransaction.Create("Payment", 1,
            [
                LedgerEntry.Debit("usd-clearing", new Money(100, "USD")),
                LedgerEntry.Credit("merchant-payable", new Money(100, "TWD")),
            ]));
    }

    [Fact]
    public void Entry_NegativeAmount_Throws()
    {
        // 方向只由 Direction 表達。重整前原型寫過 Debit + (-100)，是雙重編碼。
        Assert.Throws<ArgumentException>(() =>
            LedgerEntry.Debit("psp-clearing-account", Twd(-100)));
    }
}
