using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Reserves;

/// <summary>
/// 準備金扣留（design/05-reserve-negative-balance.md）。capture 時建立，
/// 排程到期時無條件釋放進 merchant-payable——不管當下 merchant-payable 是正是負，
/// 對沖負餘額只是釋放的自然結果，不需要額外機制。
/// </summary>
public class ReserveHold
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0。這張表只在內部使用，不建 PublicId。</summary>
    public long Id { get; private set; }

    public long PaymentId { get; private set; }

    public long AmountMinorUnit { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public DateTimeOffset ReleaseDate { get; private set; }

    public ReserveHoldStatus Status { get; private set; } = ReserveHoldStatus.Held;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ReleasedAt { get; private set; }

    public Money Amount => new(AmountMinorUnit, Currency);

    private ReserveHold() { } // EF Core

    public ReserveHold(long paymentId, Money amount, DateTimeOffset releaseDate, DateTimeOffset? createdAt = null)
    {
        if (!amount.IsPositive)
        {
            throw new ArgumentException($"準備金金額必須為正數（收到 {amount}）", nameof(amount));
        }

        PaymentId = paymentId;
        AmountMinorUnit = amount.MinorUnit;
        Currency = amount.Currency;
        ReleaseDate = releaseDate;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// 排程到期時呼叫。純內部操作，沒有外部依賴，時間到即可原子完成
    /// （對比 Refund/Dispute 的 Pending 要等 PSP／卡組織回應）。
    /// </summary>
    public bool TryRelease(DateTimeOffset now)
    {
        if (Status != ReserveHoldStatus.Held || now < ReleaseDate)
        {
            return false;
        }

        Status = ReserveHoldStatus.Released;
        ReleasedAt = now;
        return true;
    }
}
