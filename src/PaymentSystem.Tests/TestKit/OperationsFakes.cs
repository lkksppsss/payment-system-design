using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Operations;

namespace PaymentSystem.Tests.TestKit;

/// <summary>全域撥款開關的記憶體版（正式版存在檔案，見 FilePayoutGate）。預設開啟，讓既有撥款測試不用管它。</summary>
public class InMemoryPayoutGate : IPayoutGate
{
    public bool IsOpen { get; private set; } = true;

    public string Description { get; private set; } = "in-memory";

    public void Open(string reason)
    {
        IsOpen = true;
        Description = reason;
    }

    public void Close(string reason)
    {
        IsOpen = false;
        Description = reason;
    }
}

public class InMemoryPayoutGateHistoryRepository : IPayoutGateHistoryRepository
{
    public List<PayoutGateHistory> Items { get; } = new();

    public void Add(PayoutGateHistory history) => Items.Add(history);
}

/// <summary>
/// 依序回傳預先排好的報告：第一次呼叫回第一份、第二次回第二份……，超出就一直回最後一份。
/// 用來模擬「第一輪不成立、第二輪恢復」（並發造成的短暫不等）與「兩輪都不成立」。
/// </summary>
public class FakeConservationQueries(params ConservationReport[] reports) : IConservationQueries
{
    private int _calls;

    public int Calls => _calls;

    public Task<ConservationReport> RunAsync()
    {
        int index = Math.Min(_calls, reports.Length - 1);
        _calls++;
        return Task.FromResult(reports[index]);
    }
}

public class FakeStuckStateQueries(StuckStateCounts counts) : IStuckStateQueries
{
    public Task<StuckStateCounts> CountAsync(DateTimeOffset now, TimeSpan pendingThreshold) => Task.FromResult(counts);
}

public class InMemoryJobHeartbeatRepository : IJobHeartbeatRepository
{
    private readonly Dictionary<string, JobHeartbeat> _items = new();

    public Task EnsureSeededAsync(string jobName, int expectedIntervalSeconds, DateTimeOffset now)
    {
        _items.TryAdd(jobName, JobHeartbeat.Seed(jobName, expectedIntervalSeconds, now));
        return Task.CompletedTask;
    }

    public Task RecordSuccessAsync(string jobName, int expectedIntervalSeconds, DateTimeOffset now, int scanned, int found, int handled)
    {
        if (!_items.TryGetValue(jobName, out JobHeartbeat? heartbeat))
        {
            heartbeat = JobHeartbeat.Seed(jobName, expectedIntervalSeconds, now);
            _items[jobName] = heartbeat;
        }

        heartbeat.RecordSuccess(now, scanned, found, handled, expectedIntervalSeconds);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<JobHeartbeat>> GetAllAsync() => Task.FromResult<IReadOnlyList<JobHeartbeat>>(_items.Values.ToList());
}
