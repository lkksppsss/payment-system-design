using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>IReconciliationRepository 的 EF Core 實作，比照 EfRefundRepository 的寫法。</summary>
public class EfReconciliationRepository(PaymentSystemDbContext db) : IReconciliationRepository
{
    public void Add(ReconciliationDiscrepancy discrepancy) => db.ReconciliationDiscrepancies.Add(discrepancy);

    public void Discard(ReconciliationDiscrepancy discrepancy) => db.Entry(discrepancy).State = EntityState.Detached;

    public async Task<ReconciliationBucketRun?> GetBucketRunAsync(DateOnly batchDate, int bucketNo) =>
        await db.ReconciliationBucketRuns.FirstOrDefaultAsync(r => r.BatchDate == batchDate && r.BucketNo == bucketNo);

    public void AddBucketRun(ReconciliationBucketRun run) => db.ReconciliationBucketRuns.Add(run);

    public void DiscardBucketRun(ReconciliationBucketRun run) => db.Entry(run).State = EntityState.Detached;

    public async Task ReloadBucketRunAsync(ReconciliationBucketRun run) => await db.Entry(run).ReloadAsync();
}
