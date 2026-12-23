using PaymentSystem.Domain.Notifications;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>MerchantNotification 的 repository，跟其他 Aggregate 同一個角色分工。</summary>
public interface IMerchantNotificationRepository
{
    void Add(MerchantNotification notification);

    /// <summary>同一筆付款同一種通知是否已存在——PSP 可能用不同 event ID 重送同一件事，
    /// event ID 去重擋不到，靠這個與 (PaymentId, Type) UNIQUE 鍵兜底。</summary>
    Task<bool> ExistsAsync(long paymentId, MerchantNotificationType type);
}
