using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Payouts;

/// <summary>
/// 商家請款撥款（design/07-merchant-payout.md）。**2026-09-30翻案補上 MerchantId**——
/// 原本「不掛 MerchantId」的理由是「反正只有單一商家」，但凍結的規模數字本來就是
/// 「商家數量級：上百個」，這個簡化從一開始就跟約束矛盾，不是新出現的需求。
/// 兩階段，比照 <see cref="Refunds.Refund"/> 的 Create/Complete 分工：這裡建立時只佔用額度、
/// 不記分錄；分錄在確認結果（Succeeded/Failed）那一步才記。
/// </summary>
public class PayoutRequest
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0；只在內部（外鍵、join）使用，不對外輸出。</summary>
    public long Id { get; private set; }

    /// <summary>對外識別（API 路由／DTO／webhook）：建構時隨機產生、建立後不可變，DB 唯一索引。不可被枚舉。</summary>
    public Guid PublicId { get; private set; } = Guid.NewGuid();

    /// <summary>要撥給哪個商家（見類別註解的翻案理由）。</summary>
    public long MerchantId { get; private set; }

    public long AmountMinorUnit { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public PayoutStatus Status { get; private set; } = PayoutStatus.Pending;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>
    /// 樂觀並發權杖，比照 <see cref="Refunds.Refund.RowVersion"/>——防兩筆重複的「確認結果」
    /// 同時到達造成雙重入帳。
    /// </summary>
    public byte[] RowVersion { get; private set; } = [];

    public Money Amount => new(AmountMinorUnit, Currency);

    private PayoutRequest() { } // EF Core

    public PayoutRequest(long merchantId, Money amount, DateTimeOffset? createdAt = null)
    {
        if (merchantId <= 0)
        {
            throw new ArgumentException("MerchantId 不可為空", nameof(merchantId));
        }

        if (!amount.IsPositive)
        {
            throw new ArgumentException($"撥款金額必須為正數（收到 {amount}）", nameof(amount));
        }

        MerchantId = merchantId;
        AmountMinorUnit = amount.MinorUnit;
        Currency = amount.Currency;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Pending -> Succeeded / Failed。跟 <see cref="Refunds.Refund.TryTransitionTo"/> 同一個模式：
    /// 合法才真的改變狀態並回傳 true。不管轉哪個目標狀態，呼叫端都要對稱釋放
    /// <see cref="PayoutReservation"/> 佔用的額度（見 design/07-merchant-payout.md「為何這樣選」）。
    /// </summary>
    public bool TryTransitionTo(PayoutStatus target, DateTimeOffset? resolvedAt = null)
    {
        if (Status != PayoutStatus.Pending)
        {
            return false;
        }

        if (target != PayoutStatus.Succeeded && target != PayoutStatus.Failed)
        {
            return false;
        }

        Status = target;
        ResolvedAt = resolvedAt ?? DateTimeOffset.UtcNow;
        return true;
    }
}
