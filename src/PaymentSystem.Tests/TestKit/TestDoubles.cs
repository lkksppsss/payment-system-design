using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// 記憶體道具沒有交易可提交，SaveChanges 是 no-op。
/// 它存在的意義是讓應用層的程式碼在測試裡走的路徑跟正式環境完全一樣。
/// </summary>
public class NoOpUnitOfWork : IUnitOfWork
{
    public int SaveChangesCallCount { get; private set; }

    public Task SaveChangesAsync() => Task.FromResult(SaveChangesCallCount++);
}

/// <summary>時間固定的 clock，測 TTL 過期那一刻要用。</summary>
public class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = now;

    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}
