namespace PaymentSystem.Domain.Merchants;

/// <summary>
/// 商家（量級 ×100 演練發現：`merchant-payable` 原先就是全商家共用單一列，
/// 但已凍結「商家數量級：上百個，系統角色＝聚合層/PSP」——這個決定從一開始就跟約束
/// 互相矛盾，不是「以後商家變多才要處理」的未來假設。design/07-merchant-payout.md 原本
/// 「不建 Merchant」的決定在此翻案。只放能撐起子帳查詢與撥款對象識別的最小欄位，
/// 銀行帳戶等撥款細節不在這次範圍內。
/// </summary>
public class Merchant
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0；只在內部（外鍵、join）使用，不對外輸出。</summary>
    public long Id { get; private set; }

    /// <summary>對外識別（API 路由／DTO／webhook）：建構時隨機產生、建立後不可變，DB 唯一索引。不可被枚舉。</summary>
    public Guid PublicId { get; private set; } = Guid.NewGuid();

    public string Name { get; private set; } = string.Empty;

    /// <summary>
    /// 撥款是否被關閉（2026-10-22，design/08-conservation-checks.md）：守恆檢查發現這個商家的帳不對時由系統自動關閉，
    /// **重新開放一律人工**（維運操作、說明必填）。只擋「申請新撥款」；已經送出的 Pending 撥款仍可確認結果，
    /// 因為確認是在記錄已發生的事實，不該被擋。
    /// </summary>
    public bool PayoutsBlocked { get; private set; }

    public string? PayoutsBlockedReason { get; private set; }

    public DateTimeOffset? PayoutsBlockedAt { get; private set; }

    private Merchant() { } // EF Core

    public Merchant(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("商家名稱不可為空", nameof(name));
        }

        Name = name;
    }

    /// <summary>關閉撥款。已經關閉時回傳 false（不覆蓋第一次關閉的原因與時間）。</summary>
    public bool BlockPayouts(string reason, DateTimeOffset? at = null)
    {
        if (PayoutsBlocked)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("關閉撥款必須說明原因", nameof(reason));
        }

        PayoutsBlocked = true;
        PayoutsBlockedReason = reason;
        PayoutsBlockedAt = at ?? DateTimeOffset.UtcNow;
        return true;
    }

    /// <summary>重新開放撥款。本來就沒關閉時回傳 false。</summary>
    public bool UnblockPayouts()
    {
        if (!PayoutsBlocked)
        {
            return false;
        }

        PayoutsBlocked = false;
        PayoutsBlockedReason = null;
        PayoutsBlockedAt = null;
        return true;
    }
}
