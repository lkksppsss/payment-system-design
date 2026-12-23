using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>只動 change tracker，提交交給 IUnitOfWork（跟其他 repository 同一個分工）。</summary>
public class EfPayoutGateHistoryRepository(PaymentSystemDbContext db) : IPayoutGateHistoryRepository
{
    public void Add(PayoutGateHistory history) => db.PayoutGateHistories.Add(history);
}
