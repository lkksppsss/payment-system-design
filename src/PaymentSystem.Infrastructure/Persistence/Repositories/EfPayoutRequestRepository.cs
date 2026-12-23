using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>IPayoutRequestRepository 的 EF Core 實作，比照 EfRefundRepository 的寫法。</summary>
public class EfPayoutRequestRepository(PaymentSystemDbContext db) : IPayoutRequestRepository
{
    public PayoutRequest? GetById(long id) => db.PayoutRequests.FirstOrDefault(p => p.Id == id);

    public PayoutRequest? GetByPublicId(Guid publicId) => db.PayoutRequests.FirstOrDefault(p => p.PublicId == publicId);

    public void Add(PayoutRequest payoutRequest) => db.PayoutRequests.Add(payoutRequest);

    public void Save(PayoutRequest payoutRequest)
    {
        if (db.Entry(payoutRequest).State == EntityState.Detached)
        {
            db.PayoutRequests.Add(payoutRequest);
        }
    }

    public void Discard(PayoutRequest payoutRequest) => db.Entry(payoutRequest).State = EntityState.Detached;

    public Task ReloadAsync(PayoutRequest payoutRequest) => db.Entry(payoutRequest).ReloadAsync();
}
