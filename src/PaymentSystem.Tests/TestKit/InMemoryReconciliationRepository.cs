using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// ReconciliationDiscrepancy 的記憶體測試道具，**自帶 UNIQUE constraint 模擬**——其他 InMemory
/// repository 不需要這個，是因為沒有其他測試需要驗證「批次重跑不重複寫入」這個依賴 DB UNIQUE
/// constraint 才會出現的行為。<see cref="SaveChangesAsync"/> 檢查即將寫入的
/// (PspTransactionId, Type, ReconciliationBatchDate) 是否已存在，衝突就丟 DbUpdateException，
/// 跟真實 EF Core 的行為一致——RunReconciliationHandler 就是靠這個例外判斷「這筆已經記過了」。
/// 同時實作 <see cref="IUnitOfWork"/>：兩者需要共用同一份待寫入/已寫入狀態，分開兩個類別反而要另外傳遞狀態。
/// </summary>
public class InMemoryReconciliationRepository : IReconciliationRepository, IUnitOfWork
{
    private readonly HashSet<(string PspTransactionId, DiscrepancyType Type, DateOnly BatchDate)> _committedKeys = new();
    private readonly List<ReconciliationDiscrepancy> _pending = new();
    private readonly IdentitySequence _identity = new();

    private readonly Dictionary<(DateOnly BatchDate, int BucketNo), ReconciliationBucketRun> _runs = new();
    private readonly List<ReconciliationBucketRun> _pendingRuns = new();

    public List<ReconciliationDiscrepancy> Committed { get; } = new();

    /// <summary>已提交的分桶進度（測試斷言用）。</summary>
    public IReadOnlyCollection<ReconciliationBucketRun> BucketRuns => _runs.Values;

    public void Add(ReconciliationDiscrepancy discrepancy) => _pending.Add(discrepancy);

    public void Discard(ReconciliationDiscrepancy discrepancy) => _pending.Remove(discrepancy);

    public Task<ReconciliationBucketRun?> GetBucketRunAsync(DateOnly batchDate, int bucketNo) =>
        Task.FromResult(_runs.GetValueOrDefault((batchDate, bucketNo)));

    public void AddBucketRun(ReconciliationBucketRun run) => _pendingRuns.Add(run);

    public void DiscardBucketRun(ReconciliationBucketRun run) => _pendingRuns.Remove(run);

    /// <summary>記憶體道具沒有「資料庫真實狀態」可重讀，No-op（同 InMemoryPaymentRepository.ReloadAsync）。</summary>
    public Task ReloadBucketRunAsync(ReconciliationBucketRun run) => Task.CompletedTask;

    public Task SaveChangesAsync()
    {
        // 模擬複合主鍵 (BatchDate, BucketNo)：同一桶重複插入就丟 DbUpdateException（別的 worker 先認領了）。
        foreach (var run in _pendingRuns.ToList())
        {
            _pendingRuns.Remove(run);

            if (!_runs.TryAdd((run.BatchDate, run.BucketNo), run))
            {
                throw new DbUpdateException("Duplicate key（模擬 BucketRun 複合主鍵衝突）");
            }
        }

        // 一次 RecordAsync 呼叫只會待寫入一筆，但用迴圈寫沒有壞處，也更貼近「整批 pending 一起提交」的語意。
        foreach (var discrepancy in _pending.ToList())
        {
            var key = (discrepancy.PspTransactionId, discrepancy.Type, discrepancy.ReconciliationBatchDate);
            _pending.Remove(discrepancy);

            if (!_committedKeys.Add(key))
            {
                throw new DbUpdateException("Duplicate key（模擬 UNIQUE constraint 衝突）");
            }

            _identity.AssignIfUnset(discrepancy); // 模擬 IDENTITY：提交時才有 Id
            Committed.Add(discrepancy);
        }

        return Task.CompletedTask;
    }
}
