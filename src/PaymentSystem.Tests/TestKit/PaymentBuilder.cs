using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// 測試用的 Payment 產生器。取代原本 Payment 上那個 internal 測試專用建構子——
/// 差別在於這裡是**沿著狀態圖的合法路徑推過去**，不是憑空把物件塞進某個狀態。
/// 好處：測試資料本身也受狀態機約束，不會出現正式流程走不到的狀態組合。
/// </summary>
public static class PaymentBuilder
{
    public const string DefaultCurrency = "TWD";
    public static Money DefaultAmount => new(1000, DefaultCurrency);
    public static Money DefaultFee => new(30, DefaultCurrency);

    public static Payment InStatus(
        PaymentStatus status, Money? amount = null, Money? fee = null, string? pspTransactionId = null,
        DateTimeOffset? capturedAt = null, DateTimeOffset? authorizedAt = null, long? merchantId = null)
    {
        // Id 與 PublicId：Id 存檔前為 0（交給記憶體道具模擬 IDENTITY），PublicId 建構時就隨機產生。
        // merchantId 預設 1：代表「已存檔的商家」（建構子要求 > 0）。
        var payment = new Payment(
            merchantId ?? 1, amount ?? DefaultAmount, fee ?? DefaultFee,
            pspTransactionId ?? $"psp_test_{Guid.NewGuid():N}");

        foreach (var step in PathTo(status))
        {
            // capturedAt／authorizedAt 只在走到對應那一步時有意義（排程用它們圈時間窗，
            // 見 Payment.CapturedAt／Payment.AuthorizedAt）。
            bool ok = step switch
            {
                PaymentStatus.Captured => payment.TryTransitionTo(step, capturedAt),
                PaymentStatus.Authorized => payment.TryTransitionTo(step, authorizedAt),
                _ => payment.TryTransitionTo(step),
            };

            if (!ok)
            {
                throw new InvalidOperationException(
                    $"PaymentBuilder 走不到 {status}：{payment.Status} → {step} 被狀態機擋下。" +
                    "如果這是預期的，代表 PathTo 要跟著更新的狀態圖改。");
            }
        }

        return payment;
    }

    private static IEnumerable<PaymentStatus> PathTo(PaymentStatus target) => target switch
    {
        PaymentStatus.Created => [],
        PaymentStatus.Authorized => [PaymentStatus.Authorized],
        PaymentStatus.Captured => [PaymentStatus.Authorized, PaymentStatus.Captured],
        PaymentStatus.Voided => [PaymentStatus.Authorized, PaymentStatus.Voided],
        PaymentStatus.Failed => [PaymentStatus.Failed],
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "PathTo 還沒涵蓋這個狀態"),
    };
}
