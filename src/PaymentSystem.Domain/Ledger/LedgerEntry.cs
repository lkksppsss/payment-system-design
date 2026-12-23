using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Ledger;

/// <summary>
/// 複式記帳的一筆分錄。<see cref="TransactionId"/> 把同一組必須一起 commit 的分錄綁在一起
/// （對應 ACID Atomicity）。<see cref="PaymentId"/> 是額外冗餘掛的方便查詢外鍵
/// （正規化與反正規化並存），可為 null——不是每筆分錄都源自 Payment（例如未來的撥款）。
///
/// 2026-09-11 兩項改變：
/// 1. **金額一律為正數，方向只由 <see cref="Direction"/> 表達**。重整前同時有 Direction
///    又靠正負號表達方向（原型寫過 <c>Debit, -100</c>），是雙重編碼——兩者不一致時沒人說了算。
/// 2. **補上幣別**。借貸相等的不變量是「**每個幣別各自平衡**」，沒有幣別就無法分組。
///
/// 只能透過 <see cref="Debit"/>／<see cref="Credit"/> 建立，且必須交給
/// <see cref="LedgerTransaction.Create"/> 才會拿到 TransactionId——**孤兒分錄在型別上就造不出來**。
/// </summary>
public class LedgerEntry
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0。這張表只在內部使用，不建 PublicId。</summary>
    public long Id { get; private set; }

    /// <summary>
    /// 由 EF 在 SaveChanges 時依導覽（<see cref="LedgerTransaction.Entries"/>）回填，外部無法自行設定。
    /// 2026-10-21 ID 遷移：Id 改成 DB 產生後，建構時拿不到交易的 Id，不能再由 Create 指派。
    /// </summary>
    public long TransactionId { get; private set; }

    public long? PaymentId { get; private set; }

    /// <summary>
    /// 子帳（subsidiary ledger）維度，只有記在 `merchant-payable` 的分錄才會有值。
    /// **不能只靠 <see cref="PaymentId"/> join 回 Payment 反查**——撥款（Payout）產生的分錄
    /// 完全沒有 PaymentId（一筆撥款不對應單一 Payment），所以這裡要冗餘直接掛，跟 PaymentId
    /// 同一種反正規化理由。`ChartOfAccount`／`merchant-payable` 這個總帳科目本身不因商家而異——
    /// 商家維度是明細帳（分錄）的事，不是科目表的事（control account vs subsidiary ledger）。
    /// </summary>
    public long? MerchantId { get; private set; }

    /// <summary>FK -> ChartOfAccount.Id</summary>
    public string AccountId { get; private set; } = string.Empty;

    public LedgerDirection Direction { get; private set; }

    /// <summary>永遠為正數；方向看 <see cref="Direction"/>。</summary>
    public long AmountMinorUnit { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public Money Amount => new(AmountMinorUnit, Currency);

    private LedgerEntry() { } // EF Core

    public static LedgerEntry Debit(string accountId, Money amount, long? paymentId = null, long? merchantId = null)
        => Create(accountId, LedgerDirection.Debit, amount, paymentId, merchantId);

    public static LedgerEntry Credit(string accountId, Money amount, long? paymentId = null, long? merchantId = null)
        => Create(accountId, LedgerDirection.Credit, amount, paymentId, merchantId);

    private static LedgerEntry Create(string accountId, LedgerDirection direction, Money amount, long? paymentId, long? merchantId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new ArgumentException("分錄一定要指定科目", nameof(accountId));
        }

        if (!amount.IsPositive)
        {
            throw new ArgumentException(
                $"分錄金額必須為正數（收到 {amount}）。方向由 Direction 表達，不用正負號——" +
                "兩種編碼並存時，它們不一致就沒人說了算。", nameof(amount));
        }

        return new LedgerEntry
        {
            AccountId = accountId,
            Direction = direction,
            AmountMinorUnit = amount.MinorUnit,
            Currency = amount.Currency,
            PaymentId = paymentId,
            MerchantId = merchantId,
        };
    }
}
