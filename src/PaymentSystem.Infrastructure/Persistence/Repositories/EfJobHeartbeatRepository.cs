using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Operations;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>
/// IJobHeartbeatRepository 的 EF Core 實作。**自己 SaveChanges**——這是排程 job 收尾時的獨立小寫入，
/// 不屬於任何 use case 的交易：心跳要記的是「這輪跑完了」，不該因為跟業務變更綁在同一個交易而一起回滾。
/// 多實例同時跑時是 last-writer-wins，沒有並發權杖——心跳只在乎「最近有沒有成功」，不需要精確。
/// </summary>
public class EfJobHeartbeatRepository(PaymentSystemDbContext db) : IJobHeartbeatRepository
{
    public async Task EnsureSeededAsync(string jobName, int expectedIntervalSeconds, DateTimeOffset now)
    {
        if (await db.JobHeartbeats.AnyAsync(h => h.JobName == jobName))
        {
            return;
        }

        db.JobHeartbeats.Add(JobHeartbeat.Seed(jobName, expectedIntervalSeconds, now));

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // 多實例同時啟動、另一台先補好了：撤掉這筆，視為已補。
            foreach (var entry in db.ChangeTracker.Entries<JobHeartbeat>().Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    public async Task RecordSuccessAsync(string jobName, int expectedIntervalSeconds, DateTimeOffset now, int scanned, int found, int handled)
    {
        JobHeartbeat? heartbeat = await db.JobHeartbeats.FirstOrDefaultAsync(h => h.JobName == jobName);
        if (heartbeat is null)
        {
            heartbeat = JobHeartbeat.Seed(jobName, expectedIntervalSeconds, now);
            db.JobHeartbeats.Add(heartbeat);
        }

        heartbeat.RecordSuccess(now, scanned, found, handled, expectedIntervalSeconds);
        await db.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<JobHeartbeat>> GetAllAsync() =>
        await db.JobHeartbeats.AsNoTracking().OrderBy(h => h.JobName).ToListAsync();
}
