using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Notifications;

namespace PaymentSystem.Tests.TestKit;

/// <summary>MerchantNotification 的記憶體測試道具；跟其他 InMemory repository 一樣，Add 立刻生效。</summary>
public class InMemoryMerchantNotificationRepository : IMerchantNotificationRepository
{
    private readonly IdentitySequence _identity = new();

    public List<MerchantNotification> Items { get; } = new();

    public void Add(MerchantNotification notification)
    {
        _identity.AssignIfUnset(notification);
        Items.Add(notification);
    }

    public Task<bool> ExistsAsync(long paymentId, MerchantNotificationType type) =>
        Task.FromResult(Items.Any(n => n.PaymentId == paymentId && n.Type == type));
}
