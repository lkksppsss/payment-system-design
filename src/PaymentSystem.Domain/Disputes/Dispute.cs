using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Disputes;

/// <summary>
/// 爭議／Chargeback（design/05-dispute-chargeback.md）。
/// 卡組織代表消費者向商家逆向請款——跟 Payment（消費者→商家）、Refund（商家主動退錢）
/// 方向都不同，是獨立物件。<see cref="PaymentId"/> 在資料庫層有 UNIQUE constraint
/// （一筆 Payment 最多一個 Dispute），見 DisputeConfiguration。
/// </summary>
public class Dispute
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0；只在內部（外鍵、join）使用，不對外輸出。</summary>
    public long Id { get; private set; }

    /// <summary>對外識別（API 路由／DTO／webhook）：建構時隨機產生、建立後不可變，DB 唯一索引。不可被枚舉。</summary>
    public Guid PublicId { get; private set; } = Guid.NewGuid();

    public long PaymentId { get; private set; }

    public long AmountMinorUnit { get; private set; }

    /// <summary>卡組織收取的固定手續費，跟爭議金額無關（不是按比例算）。</summary>
    public long FeeAmountMinorUnit { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public DisputeStatus Status { get; private set; } = DisputeStatus.Pending;

    /// <summary>商家申訴證據截止日。過期不代表我方自動判輸——輸贏權威來源是卡組織。</summary>
    public DateTimeOffset EvidenceDueBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>
    /// 樂觀並發權杖（2026-09-15）。防的是 webhook 與排程對帳「同時」判定同一筆 Dispute
    /// 的結果——沒有這個，兩邊都會在記憶體裡讀到 Status=Pending、都通過 TryTransitionTo，
    /// 判 Lost 時就會建出兩筆扣款 LedgerTransaction，跟 Refund.RowVersion 同一個理由。
    /// </summary>
    public byte[] RowVersion { get; private set; } = [];

    public Money Amount => new(AmountMinorUnit, Currency);

    public Money Fee => new(FeeAmountMinorUnit, Currency);

    private Dispute() { } // EF Core

    public Dispute(long paymentId, Money amount, Money fee, DateTimeOffset evidenceDueBy, DateTimeOffset? createdAt = null)
    {
        if (!amount.IsPositive)
        {
            throw new ArgumentException($"爭議金額必須為正數（收到 {amount}）", nameof(amount));
        }

        if (fee.Currency != amount.Currency)
        {
            throw new ArgumentException(
                $"手續費幣別（{fee.Currency}）必須跟爭議金額幣別（{amount.Currency}）一致", nameof(fee));
        }

        PaymentId = paymentId;
        AmountMinorUnit = amount.MinorUnit;
        FeeAmountMinorUnit = fee.MinorUnit;
        Currency = amount.Currency;
        EvidenceDueBy = evidenceDueBy;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Pending -> Won / Lost。**這個方法本身不判斷該不該轉**——呼叫端要確保是權威來源
    /// （卡組織 webhook，或排程對帳主動查詢到的結果）觸發的，不是我方自己的時鐘單方認定。
    /// 見 design/05-dispute-chargeback.md 的排程／webhook 分工。
    /// </summary>
    public bool TryTransitionTo(DisputeStatus target, DateTimeOffset? resolvedAt = null)
    {
        if (Status != DisputeStatus.Pending)
        {
            return false;
        }

        if (target != DisputeStatus.Won && target != DisputeStatus.Lost)
        {
            return false;
        }

        Status = target;
        ResolvedAt = resolvedAt ?? DateTimeOffset.UtcNow;
        return true;
    }
}
