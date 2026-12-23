using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Disputes;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>IDisputeRepository 的 EF Core 實作，比照 EfRefundRepository 的寫法。</summary>
public class EfDisputeRepository(PaymentSystemDbContext db) : IDisputeRepository
{
    public Dispute? GetById(long id) => db.Disputes.FirstOrDefault(d => d.Id == id);

    public Dispute? GetByPublicId(Guid publicId) => db.Disputes.FirstOrDefault(d => d.PublicId == publicId);

    public Dispute? GetByPaymentId(long paymentId) => db.Disputes.FirstOrDefault(d => d.PaymentId == paymentId);

    public void Add(Dispute dispute) => db.Disputes.Add(dispute);

    public void Save(Dispute dispute)
    {
        if (db.Entry(dispute).State == EntityState.Detached)
        {
            db.Disputes.Add(dispute);
        }
    }

    public void Discard(Dispute dispute) => db.Entry(dispute).State = EntityState.Detached;

    public Task ReloadAsync(Dispute dispute) => db.Entry(dispute).ReloadAsync();
}
