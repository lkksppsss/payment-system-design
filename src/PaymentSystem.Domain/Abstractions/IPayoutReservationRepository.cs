using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>PayoutReservation 的 repository——一個商家、一個幣別一列，沒有 GetById，只有「拿到那一列」的語意。</summary>
public interface IPayoutReservationRepository
{
    /// <summary>
    /// 有就回傳既有那一列，沒有（這個商家、這個幣別第一次收到撥款請求）就建一列空的回傳。
    /// **已知、接受的邊界情況**：同一個商家、同一個幣別同時是史上第一次呼叫這個方法，理論上都會
    /// 嘗試插入同一個複合主鍵 (MerchantId, Currency)，第二個會撞 PK 衝突——這只可能發生在
    /// 這個商家這個幣別生命週期裡唯一一次「還沒有這一列」的窗口，之後永遠靠 RowVersion CAS 保護；
    /// 比照 AuthorizePaymentHandler 對 PspTransactionId UNIQUE 衝突的態度，不為這個一次性窗口
    /// 另外寫重試機制。
    /// </summary>
    Task<PayoutReservation> GetOrCreateAsync(long merchantId, string currency);

    void Save(PayoutReservation reservation);

    Task ReloadAsync(PayoutReservation reservation);
}
