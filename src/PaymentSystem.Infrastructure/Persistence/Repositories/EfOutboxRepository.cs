using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>IOutboxRepository 的 EF Core 實作。只動 change tracker，提交交給 IUnitOfWork。</summary>
public class EfOutboxRepository(PaymentSystemDbContext db) : IOutboxRepository
{
    public void Add(OutboxMessage message) => db.OutboxMessages.Add(message);

    public void Discard(OutboxMessage message) => db.Entry(message).State = EntityState.Detached;

    public async Task<IReadOnlyList<OutboxMessage>> GetDueAsync(DateTimeOffset now, int take) =>
        await db.OutboxMessages
            .Where(m => m.Status == OutboxStatus.Pending && m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt)
            .ThenBy(m => m.Id)
            .Take(take)
            .ToListAsync();

    public async Task<OutboxMessage?> GetByEventIdAsync(Guid eventId) =>
        await db.OutboxMessages.FirstOrDefaultAsync(m => m.EventId == eventId);

    public async Task<IReadOnlyList<OutboxMessage>> GetForMerchantAfterAsync(long merchantId, long afterId, int take) =>
        await db.OutboxMessages.AsNoTracking()
            .Where(m => m.MerchantId == merchantId && m.Id > afterId)
            .OrderBy(m => m.Id)
            .Take(take)
            .ToListAsync();

    public async Task<IReadOnlyList<OutboxMessage>> GetDeadForMerchantAsync(long merchantId) =>
        await db.OutboxMessages
            .Where(m => m.MerchantId == merchantId && m.Status == OutboxStatus.Dead)
            .OrderBy(m => m.Id)
            .ToListAsync();

    public async Task<OutboxStats> GetStatsAsync(DateTimeOffset now)
    {
        int pending = await db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.Pending);
        int retrying = await db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.Pending && m.AttemptCount > 0);
        int dead = await db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.Dead);
        int deadMerchants = await db.OutboxMessages.Where(m => m.Status == OutboxStatus.Dead).Select(m => m.MerchantId).Distinct().CountAsync();

        DateTimeOffset? oldest = await db.OutboxMessages
            .Where(m => m.Status == OutboxStatus.Pending)
            .MinAsync(m => (DateTimeOffset?)m.CreatedAt);

        long oldestAge = oldest is null ? 0 : Math.Max(0, (long)(now - oldest.Value).TotalSeconds);
        return new OutboxStats(pending, dead, deadMerchants, oldestAge, retrying);
    }

    public Task ReloadAsync(OutboxMessage message) => db.Entry(message).ReloadAsync();
}
