using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>ReconciliationDiscrepancy 的 repository，跟其他 Aggregate 同一個角色分工。</summary>
public interface IReconciliationRepository
{
    void Add(ReconciliationDiscrepancy discrepancy);

    /// <summary>撤銷一筆還沒真的提交的 Add——UNIQUE constraint 衝突後用，跟
    /// IRefundRepository.Discard 同一個理由：change tracker 裡撤掉，否則下次 SaveChanges 還會嘗試插入。</summary>
    void Discard(ReconciliationDiscrepancy discrepancy);

    // ── 分桶進度（2026-10-21，design/07-reconciliation-scale.md）──

    /// <summary>某批次日期某個 bucket 的進度紀錄；沒有則回 null。</summary>
    Task<ReconciliationBucketRun?> GetBucketRunAsync(DateOnly batchDate, int bucketNo);

    void AddBucketRun(ReconciliationBucketRun run);

    /// <summary>撤銷一筆還沒真的提交的 AddBucketRun（PK 衝突＝別的 worker 先認領了）。</summary>
    void DiscardBucketRun(ReconciliationBucketRun run);

    /// <summary>重新認領逾時桶遇到並發衝突後，把追蹤中的物件重讀成資料庫現在的真實狀態。</summary>
    Task ReloadBucketRunAsync(ReconciliationBucketRun run);
}
