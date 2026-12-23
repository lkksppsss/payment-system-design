namespace PaymentSystem.Domain.Operations;

/// <summary>
/// 排程 job 的心跳（design/08-stuck-detection-and-outbox-giveup.md §5）：每次**成功**跑完更新一列。
/// 告警條件是「訊號缺席」——<c>now − LastSuccessAt &gt; 2 × 排程間隔</c>——所以 job 根本沒執行、
/// 或查詢寫錯卻回報成功，都不會因為「沒有失敗訊號」而被漏掉。
/// 啟動時為每支 job 補一列（<see cref="Seed"/>），避免部署後到第一次排程之前被誤判為過期。
/// </summary>
public class JobHeartbeat
{
    public string JobName { get; private set; } = string.Empty;

    /// <summary>排程的預期間隔（秒）。</summary>
    public int ExpectedIntervalSeconds { get; private set; }

    public DateTimeOffset LastSuccessAt { get; private set; }

    /// <summary>最近一輪掃描／檢查的筆數、發現的筆數、處理的筆數。</summary>
    public int LastScanned { get; private set; }

    public int LastFound { get; private set; }

    public int LastHandled { get; private set; }

    /// <summary>連續幾輪「掃描筆數為 0」。每輪輸出本身可疑的訊號：查詢寫錯回 0，job 會回報成功，心跳照樣更新。</summary>
    public int ConsecutiveQuietRuns { get; private set; }

    private JobHeartbeat() { } // EF Core

    public static JobHeartbeat Seed(string jobName, int expectedIntervalSeconds, DateTimeOffset now) => new()
    {
        JobName = jobName,
        ExpectedIntervalSeconds = expectedIntervalSeconds,
        LastSuccessAt = now,
    };

    public void RecordSuccess(DateTimeOffset now, int scanned, int found, int handled, int? expectedIntervalSeconds = null)
    {
        LastSuccessAt = now;
        LastScanned = scanned;
        LastFound = found;
        LastHandled = handled;
        ConsecutiveQuietRuns = scanned == 0 ? ConsecutiveQuietRuns + 1 : 0;

        if (expectedIntervalSeconds is not null)
        {
            ExpectedIntervalSeconds = expectedIntervalSeconds.Value;
        }
    }

    public bool IsStale(DateTimeOffset now) => now - LastSuccessAt > TimeSpan.FromSeconds(2L * ExpectedIntervalSeconds);
}
