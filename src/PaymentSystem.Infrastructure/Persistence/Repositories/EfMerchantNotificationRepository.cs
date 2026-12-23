using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Notifications;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>IMerchantNotificationRepository 的 EF Core 實作，比照 EfReconciliationRepository 的寫法。</summary>
public class EfMerchantNotificationRepository(PaymentSystemDbContext db) : IMerchantNotificationRepository
{
    public void Add(MerchantNotification notification) => db.MerchantNotifications.Add(notification);

    public async Task<bool> ExistsAsync(long paymentId, MerchantNotificationType type) =>
        await db.MerchantNotifications.AnyAsync(n => n.PaymentId == paymentId && n.Type == type);
}
