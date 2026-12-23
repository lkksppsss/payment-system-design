namespace PaymentSystem.Domain.Notifications;

/// <summary>
/// 要送給商家的通知（2026-10-22，design/07-authorization-expiry-scale.md §6）。
/// 先把「該通知商家」這個事實跟狀態變更同一個交易記下來，實際送達之後由 Outbox 搬運程序負責
/// （那一塊目前只有設計，沒有落地）。
/// </summary>
public class MerchantNotification
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0。內部表，不建 PublicId。</summary>
    public long Id { get; private set; }

    public long MerchantId { get; private set; }

    public long PaymentId { get; private set; }

    public MerchantNotificationType Type { get; private set; }

    public MerchantNotificationStatus Status { get; private set; } = MerchantNotificationStatus.Pending;

    public DateTimeOffset CreatedAt { get; private set; }

    private MerchantNotification() { } // EF Core

    private MerchantNotification(long merchantId, long paymentId, MerchantNotificationType type, DateTimeOffset createdAt)
    {
        MerchantId = merchantId;
        PaymentId = paymentId;
        Type = type;
        CreatedAt = createdAt;
    }

    public static MerchantNotification ReauthorizationRequired(long merchantId, long paymentId, DateTimeOffset? createdAt = null) =>
        new(merchantId, paymentId, MerchantNotificationType.ReauthorizationRequired, createdAt ?? DateTimeOffset.UtcNow);
}
