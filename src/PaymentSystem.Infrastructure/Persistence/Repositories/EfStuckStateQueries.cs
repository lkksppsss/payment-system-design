using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Operations;
using PaymentSystem.Domain.Payouts;
using PaymentSystem.Domain.Reconciliation;
using PaymentSystem.Domain.Refunds;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

public class EfStuckStateQueries(PaymentSystemDbContext db) : IStuckStateQueries
{
    public async Task<StuckStateCounts> CountAsync(DateTimeOffset now, TimeSpan pendingThreshold)
    {
        DateTimeOffset pendingCutoff = now - pendingThreshold;
        DateTimeOffset over24 = now.AddHours(-24);
        DateTimeOffset over72 = now.AddHours(-72);

        int refundsTotal = await db.Refunds.CountAsync(r => r.Status == RefundStatus.Pending);
        int refundsStuck = await db.Refunds.CountAsync(r => r.Status == RefundStatus.Pending && r.CreatedAt <= pendingCutoff);

        int payoutsTotal = await db.PayoutRequests.CountAsync(p => p.Status == PayoutStatus.Pending);
        int payoutsStuck = await db.PayoutRequests.CountAsync(p => p.Status == PayoutStatus.Pending && p.CreatedAt <= pendingCutoff);

        int openTotal = await db.ReconciliationDiscrepancies.CountAsync(d => d.Status == ReconciliationDiscrepancyStatus.Open);
        int open24 = await db.ReconciliationDiscrepancies.CountAsync(d => d.Status == ReconciliationDiscrepancyStatus.Open && d.CreatedAt <= over24);
        int open72 = await db.ReconciliationDiscrepancies.CountAsync(d => d.Status == ReconciliationDiscrepancyStatus.Open && d.CreatedAt <= over72);

        return new StuckStateCounts(refundsTotal, refundsStuck, payoutsTotal, payoutsStuck, openTotal, open24, open72);
    }
}
