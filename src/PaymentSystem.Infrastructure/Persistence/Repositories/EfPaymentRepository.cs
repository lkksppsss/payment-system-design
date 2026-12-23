using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>
/// IPaymentRepository 的 EF Core 實作。
/// **不呼叫 SaveChanges**（2026-09-11 改）——見 <see cref="IUnitOfWork"/>。
/// </summary>
public class EfPaymentRepository(PaymentSystemDbContext db) : IPaymentRepository
{
    public Payment? GetById(long id)
    {
        return db.Payments.FirstOrDefault(p => p.Id == id);
    }

    public Payment? GetByPublicId(Guid publicId)
    {
        return db.Payments.FirstOrDefault(p => p.PublicId == publicId);
    }

    public Payment? GetByPspTransactionId(string pspTransactionId)
    {
        return db.Payments.FirstOrDefault(p => p.PspTransactionId == pspTransactionId);
    }

    public void Save(Payment payment)
    {
        // 從 GetById 讀出來的是既有 tracked entity，change tracker 已經在盯著它，
        // 改完屬性等 SaveChanges 就會生出對的 UPDATE。只有「這個 Id 目前沒被 tracking」
        // 才需要明講是新增。
        if (db.Entry(payment).State == EntityState.Detached)
        {
            db.Payments.Add(payment);
        }
    }

    public Task ReloadAsync(Payment payment) => db.Entry(payment).ReloadAsync();

    public async Task<IReadOnlyList<Payment>> GetCapturedBetweenAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, int bucketNo)
    {
        return await db.Payments
            .Where(p => p.PspBucket == bucketNo && p.Status == PaymentStatus.Captured && p.CapturedAt >= fromInclusive && p.CapturedAt < toExclusive)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Payment>> GetAuthorizedBeforeAsync(DateTimeOffset cutoff, int take, AuthorizedCursor? after = null)
    {
        IQueryable<Payment> query = db.Payments
            .Where(p => p.Status == PaymentStatus.Authorized && p.AuthorizedAt < cutoff);

        if (after is not null)
        {
            DateTimeOffset afterAt = after.AuthorizedAt;
            long afterId = after.Id;
            query = query.Where(p => p.AuthorizedAt > afterAt || (p.AuthorizedAt == afterAt && p.Id > afterId));
        }

        return await query
            .OrderBy(p => p.AuthorizedAt)
            .ThenBy(p => p.Id)
            .Take(take)
            .ToListAsync();
    }
}
