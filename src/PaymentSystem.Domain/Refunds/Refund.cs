using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Refunds;

/// <summary>
/// 退款（design/05-refund.md）。獨立於 Payment 狀態機之外——
/// 一筆 Payment 可以有多筆 Refund（分批部分退），跟 Dispute（一對零或一）不同。
/// </summary>
public class Refund
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0；只在內部（外鍵、join）使用，不對外輸出。</summary>
    public long Id { get; private set; }

    /// <summary>對外識別（API 路由／DTO／webhook）：建構時隨機產生、建立後不可變，DB 唯一索引。不可被枚舉。</summary>
    public Guid PublicId { get; private set; } = Guid.NewGuid();

    public long PaymentId { get; private set; }

    public long AmountMinorUnit { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public RefundStatus Status { get; private set; } = RefundStatus.Pending;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>
    /// 樂觀並發權杖（2026-09-15）。防的是兩筆重複的「確認結果」同時到達
    /// （比照真實 webhook 可能重送／或這裡的手動觸發版本被重複呼叫）——沒有這個，
    /// 兩邊都會在記憶體裡讀到 Status=Pending、都通過 TryTransitionTo，
    /// 就會對同一筆 Refund 建出兩筆 LedgerTransaction，雙重入帳，跟的
    /// capture 競態同一類問題。
    /// </summary>
    public byte[] RowVersion { get; private set; } = [];

    public Money Amount => new(AmountMinorUnit, Currency);

    private Refund() { } // EF Core

    /// <summary>
    /// 唯一建立入口。**不在這裡檢查「有沒有超過 Payment 可退餘額」**——那個不變量歸
    /// <see cref="Payments.Payment.TryReserveRefund"/> 管：讀取＋檢查＋CAS寫入必須是一體的，
    /// 拆到 Refund 建構子裡會失去原子性。呼叫端一定要先呼叫
    /// <c>Payment.TryReserveRefund</c> 拿到 true，才能建立這筆 Refund。
    /// </summary>
    public Refund(long paymentId, Money amount, DateTimeOffset? createdAt = null)
    {
        if (!amount.IsPositive)
        {
            throw new ArgumentException($"退款金額必須為正數（收到 {amount}）", nameof(amount));
        }

        PaymentId = paymentId;
        AmountMinorUnit = amount.MinorUnit;
        Currency = amount.Currency;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Pending -> Succeeded / Failed。跟 <see cref="Payments.Payment.TryTransitionTo"/> 同一個模式：
    /// 合法才真的改變狀態並回傳 true。轉 Failed 時呼叫端要記得對稱呼叫
    /// <c>Payment.ReleaseRefundReservation</c> 把佔用的額度還回去。
    /// </summary>
    public bool TryTransitionTo(RefundStatus target, DateTimeOffset? resolvedAt = null)
    {
        if (Status != RefundStatus.Pending)
        {
            return false;
        }

        if (target != RefundStatus.Succeeded && target != RefundStatus.Failed)
        {
            return false;
        }

        Status = target;
        ResolvedAt = resolvedAt ?? DateTimeOffset.UtcNow;
        return true;
    }
}
