using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Payouts;

/// <summary>
/// 一個商家、一個幣別一列（商家隔離，design/07-merchant-payout.md §2 原「單一 row（單一商家簡化）」
/// 已不成立——見 <c>Merchants.Merchant</c> 類別註解）。只鎖「目前被 Pending PayoutRequest 佔用中的
/// 總額」這一個更小的數字，**不是**即時鏡射整個 `merchant-payable` 餘額的欄位。那需要
/// `CapturePaymentHandler`／`CompleteRefundHandler`／`ResolveDisputeHandler` 三個既有 handler
/// 全部改，漣漪效應大；可用餘額改用當場查 Ledger 加總（<c>ILedgerRepository.GetAccountBalanceAsync</c>）
/// 減掉這裡鎖住的佔用額。
/// **順手修正一個原設計裡的潛在 bug**：原本固定 <c>SingletonId</c> 不分幣別，只要同時出現兩種幣別的
/// 撥款就會撞主鍵——現在複合主鍵 (MerchantId, Currency) 讓「一個商家、一個幣別」天生各自一列，
/// 這個問題自然消失，不需要另外處理。
/// </summary>
public class PayoutReservation
{
    /// <summary>要撥給哪個商家（跟 Currency 一起組成複合主鍵，見 PayoutReservationConfiguration）。</summary>
    public long MerchantId { get; private set; }

    public long ReservedAmountMinorUnit { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    /// <summary>樂觀並發權杖，比照 Payment.RowVersion——防兩筆 PayoutRequest 幾乎同時建立都想佔用同一份餘額。</summary>
    public byte[] RowVersion { get; private set; } = [];

    public Money Reserved => new(ReservedAmountMinorUnit, Currency);

    private PayoutReservation() { } // EF Core

    public static PayoutReservation CreateEmpty(long merchantId, string currency) => new() { MerchantId = merchantId, Currency = currency };

    /// <summary>
    /// CAS 佔用：<paramref name="availableBalance"/>（Ledger 當場算出的 merchant-payable 淨額）
    /// 扣掉目前已佔用的，還夠不夠這次要佔的量。通過才真的累加——檢查與寫入在同一次呼叫裡，
    /// 靠呼叫端接著 SaveChanges 的 RowVersion 比對保證原子性（見 design/07-merchant-payout.md §4
    /// 失敗模式表：兩筆幾乎同時建立都想撥光可用餘額）。
    /// </summary>
    public bool TryReserve(Money amount, Money availableBalance)
    {
        if (amount.Currency != Currency || availableBalance.Currency != Currency)
        {
            return false;
        }

        if (!amount.IsPositive)
        {
            return false;
        }

        // 先確認已佔用額度在範圍內，再以剩餘額度比較，避免加總溢位。
        if (ReservedAmountMinorUnit < 0 || ReservedAmountMinorUnit > availableBalance.MinorUnit ||
            amount.MinorUnit > availableBalance.MinorUnit - ReservedAmountMinorUnit)
        {
            return false;
        }

        ReservedAmountMinorUnit = checked(ReservedAmountMinorUnit + amount.MinorUnit);
        return true;
    }

    /// <summary>
    /// 對稱釋放——Succeeded／Failed 都要呼叫（design/07-merchant-payout.md「為何這樣選」：
    /// Succeeded 那一刻 Ledger 真實加總已經反映這筆錢減少，Reserved 若不同步釋放，
    /// 下次算可用餘額會被重複扣一次）。
    /// </summary>
    public void Release(Money amount)
    {
        if (amount.Currency != Currency || !amount.IsPositive || amount.MinorUnit > ReservedAmountMinorUnit)
        {
            throw new InvalidOperationException("釋放金額必須同幣別、為正數且不得超過已佔用額度。");
        }

        ReservedAmountMinorUnit -= amount.MinorUnit;
    }
}
