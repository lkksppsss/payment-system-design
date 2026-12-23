namespace PaymentSystem.Domain.Notifications;

public enum MerchantNotificationStatus
{
    /// <summary>已記錄、尚未送達商家。送達與重送屬 Outbox 搬運程序（design/04-outbox-retry.md、
    /// design/08-stuck-detection-and-outbox-giveup.md），目前尚未落地成 code。</summary>
    Pending,
    Sent,
}
