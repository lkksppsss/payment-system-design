using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// Ledger 這一側 Aggregate Root 的持久化入口。
///
/// 2026-09-11 從 <c>AddEntries(IEnumerable&lt;LedgerEntry&gt;)</c> 改成收整筆
/// <see cref="LedgerTransaction"/>——散裝分錄的介面讓「不平的帳」與「孤兒分錄」
/// 在型別上就是可能的，repository 只好自己再檢查一次。改成聚合之後，
/// 能傳進來的東西都已經通過 <see cref="LedgerTransaction.Create"/> 的平衡驗證，
/// **這裡不需要、也不該再驗一次**。
/// </summary>
public interface ILedgerRepository
{
    LedgerTransaction? GetById(long transactionId);

    IReadOnlyList<LedgerEntry> GetEntriesByTransactionId(long transactionId);

    void Add(LedgerTransaction transaction);

    /// <summary>
    /// 撤銷一筆還沒真的提交的 <see cref="Add"/>——用在並發衝突之後：這筆交易連同它的
    /// 分錄已經加進 change tracker，但同一次 `SaveChanges` 因為 Payment 那邊的樂觀並發
    /// 衝突整個失敗、沒有一筆真的寫進資料庫。若不撤銷，下一次 `SaveChanges` 還是會
    /// 嘗試把它插進去——正是這塊保護要防的雙重入帳（見 design/04-concurrent-capture-protection.md）。
    /// </summary>
    void Discard(LedgerTransaction transaction);

    /// <summary>
    /// 某科目、某幣別目前的淨額（Σ Credit − Σ Debit），2026-09-18 撥款功能新增——
    /// 「餘額是衍生狀態，當場查 Ledger 加總」。
    /// 回傳值的意義由呼叫端依科目性質判斷；
    /// 目前唯一用途是 `merchant-payable`（Liability），Credit−Debit 就是目前欠商家多少。
    /// <paramref name="merchantId"/>：`merchant-payable` 是 control account、
    /// 商家維度是 <see cref="LedgerEntry.MerchantId"/> 這個 subsidiary ledger 維度篩出來的，
    /// 傳 null 代表不分商家、查整個科目的總帳餘額（目前沒有呼叫端這樣用，保留給非商家科目）。
    /// </summary>
    Task<long> GetAccountBalanceAsync(string accountId, string currency, long? merchantId = null);
}
