using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Refunds;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>IRefundRepository 的 EF Core 實作，比照 EfPaymentRepository 的寫法。</summary>
public class EfRefundRepository(PaymentSystemDbContext db) : IRefundRepository
{
    public Refund? GetById(long id) => db.Refunds.FirstOrDefault(r => r.Id == id);

    public Refund? GetByPublicId(Guid publicId) => db.Refunds.FirstOrDefault(r => r.PublicId == publicId);

    public void Add(Refund refund) => db.Refunds.Add(refund);

    public void Save(Refund refund)
    {
        if (db.Entry(refund).State == EntityState.Detached)
        {
            db.Refunds.Add(refund);
        }
    }

    public void Discard(Refund refund) => db.Entry(refund).State = EntityState.Detached;

    public Task ReloadAsync(Refund refund) => db.Entry(refund).ReloadAsync();
}
