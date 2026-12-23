namespace PaymentSystem.Domain.Reconciliation;

public enum BucketRunStatus
{
    Claimed,
    Done,
}

/// <summary>
/// 對帳批次的進度紀錄（2026-10-21，design/07-reconciliation-scale.md）：一筆 ＝ 某批次日期的某個 bucket。
/// 對帳**處理完輸入不會消失**（跟授權過期不同——那個處理完 Status 就變了，資料本身就是進度），
/// 所以需要這張表記住「哪些桶做完了」，crash 重啟時跳過已完成的桶。
/// 複合主鍵 <c>(BatchDate, BucketNo)</c> 同時是「認領」的互斥機制：兩個 worker 同時插入同一桶，
/// 只有一個成功。已認領但逾時（worker 掛了）的桶可被重新認領；重做不會重複寫差異（差異表的 UNIQUE 鍵兜底）。
/// </summary>
public class ReconciliationBucketRun
{
    public DateOnly BatchDate { get; private set; }
    public int BucketNo { get; private set; }
    public BucketRunStatus Status { get; private set; }
    public DateTimeOffset ClaimedAt { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }

    /// <summary>樂觀並發權杖：保護「兩個 worker 同時重新認領同一個逾時的桶」。</summary>
    public byte[] RowVersion { get; private set; } = [];

    private ReconciliationBucketRun() { } // EF Core

    public static ReconciliationBucketRun Claim(DateOnly batchDate, int bucketNo, DateTimeOffset now) => new()
    {
        BatchDate = batchDate,
        BucketNo = bucketNo,
        Status = BucketRunStatus.Claimed,
        ClaimedAt = now,
    };

    /// <summary>已認領但逾時沒做完（worker 掛了）才可重新認領；已完成或仍在時限內的不行。</summary>
    public bool TryReclaim(DateTimeOffset now, TimeSpan timeout)
    {
        if (Status != BucketRunStatus.Claimed || now - ClaimedAt < timeout)
        {
            return false;
        }

        ClaimedAt = now;
        return true;
    }

    public void MarkDone(DateTimeOffset now)
    {
        Status = BucketRunStatus.Done;
        DoneAt = now;
    }
}
