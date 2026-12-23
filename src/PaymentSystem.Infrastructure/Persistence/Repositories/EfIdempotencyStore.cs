using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>
/// ADR-003 request log 的 EF Core 實作。
///
/// <see cref="TryStart"/> 靠 <see cref="IdempotencyRecord.Key"/> 這個主鍵的插入衝突
/// 達成原子佔位——語意跟 Redis SETNX 一樣，而且**跟業務資料在同一個資料庫**，
/// 不會出現「帳記在 SQL Server、佔位記在 Redis，兩者無法一起提交」的縫隙。
/// </summary>
public class EfIdempotencyStore(PaymentSystemDbContext db) : IIdempotencyStore
{
    public IdempotencyRecord? Get(IdempotencyScope scope)
    {
        return db.IdempotencyRecords.FirstOrDefault(r => r.MerchantId == scope.MerchantId && r.Operation == scope.Operation && r.Key == scope.Key);
    }

    public bool HasLegacyKey(string key) => db.Database.SqlQuery<int>(
        $"SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.LegacyIdempotencyRecords WHERE [Key] = {key} AND ReviewedAt IS NULL) THEN 1 ELSE 0 END AS int) AS [Value]").Single() == 1;

    public bool TryStart(IdempotencyRecord record)
    {
        EnsureIndependentReservation();
        db.IdempotencyRecords.Add(record);

        try
        {
            // 這一次提交是刻意獨立的：佔位若跟業務資料同一個交易，在提交前別人看不到它，
            // 「先搶先贏」就不成立。呼叫點（IdempotencyGuard）保證此時 change tracker
            // 裡還沒有其他待提交的變更。
            db.SaveChanges();
            return true;
        }
        catch (DbUpdateException ex) when (IsScopeConflict(ex))
        {
            // 主鍵衝突＝已經有人佔走了。把這筆從 change tracker 拿掉，
            // 否則後續任何一次 SaveChanges 都會再撞一次同樣的錯。
            db.Entry(record).State = EntityState.Detached;
            return false;
        }
    }

    private void EnsureIndependentReservation()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Reservation requires its own transaction and a clean change tracker");
    }

    internal static bool IsScopeConflict(DbUpdateException exception) =>
        exception.InnerException is SqlException sql && sql.Errors.Cast<SqlError>().Any(error =>
            error.Number is 2601 or 2627 &&
            error.Message.Contains("'PK_IdempotencyRecords_Scope'", StringComparison.Ordinal) &&
            error.Message.Contains("'dbo.IdempotencyRecords'", StringComparison.Ordinal));

    public void MarkCompleted(IdempotencyRecord record, string? responseBody)
    {
        record.Complete(responseBody);
        // 刻意不提交——要跟 payment 狀態、ledger 分錄由 IUnitOfWork 一次送出。
    }

    public int RemoveExpired(DateTimeOffset now)
    {
        // ExecuteDelete 直接下一句 DELETE，不把整批資料讀進記憶體、也不經 change tracker。
        // IX_IdempotencyRecords_ExpiresAt 這個索引就是為了它而建的。
        return db.IdempotencyRecords.Where(r => r.Operation != IdempotencyOperations.Authorize && r.ExpiresAt <= now).ExecuteDelete();
    }

    public int RemoveStaleInProgress(DateTimeOffset createdBefore)
    {
        return db.IdempotencyRecords
            .Where(r => r.Operation != IdempotencyOperations.Authorize && r.Status == IdempotencyStatus.InProgress && r.CreatedAt <= createdBefore)
            .ExecuteDelete();
    }

    public bool TryRestart(IdempotencyRecord record, string requestHash, DateTimeOffset now)
    {
        EnsureIndependentReservation();
        record.Restart(requestHash, now);

        try
        {
            // 獨立提交，理由跟 TryStart 一樣：提交前別人看不到這次重置，「先搶先贏」才成立。
            db.SaveChanges();
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            // RowVersion 對不上＝有人在檢查過期的同一瞬間先一步重置了這把 key。
            // 把它從 change tracker 拿掉，避免後續 SaveChanges 帶著這筆過期的衝突狀態。
            db.Entry(record).State = EntityState.Detached;
            return false;
        }
    }
}
