using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Infrastructure.Idempotency;

namespace PaymentSystem.Tests.Features;

/// <summary>
/// 冪等第一層（並發快速擋）的語意驗收。
/// **這一層擋的是「同一瞬間的並發」，不是「跨時間的重送」**——後者若也被擋，
/// 正常重試就再也拿不回原本已成功的結果，那正是 ADR-003 明確放棄的設計。
/// 這裡用記憶體實作測語意；正式環境的 Redis 實作是同一組語意（SETNX + DEL）。
/// </summary>
public class IdempotencyFastGateTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    [Fact]
    public void SecondConcurrentRequest_CannotAcquire()
    {
        IIdempotencyFastGate gate = new InMemoryIdempotencyFastGate();

        Assert.True(gate.TryAcquire("key-1", "a", Ttl));
        Assert.False(gate.TryAcquire("key-1", "a", Ttl));   // 同一瞬間的第二個請求
    }

    [Fact]
    public void AfterRelease_NormalRetryCanAcquire()
    {
        IIdempotencyFastGate gate = new InMemoryIdempotencyFastGate();

        gate.TryAcquire("key-1", "a", Ttl);
        gate.Release("key-1", "a");

        // 30 秒後的正常重試拿得到鎖、往下走到第二層，由 DB request log 決定重播或照做。
        Assert.True(gate.TryAcquire("key-1", "a", Ttl));
    }

    [Fact]
    public void ExpiredLock_IsReclaimed()
    {
        IIdempotencyFastGate gate = new InMemoryIdempotencyFastGate();

        // TTL 是保險絲：持有鎖的 process 掛掉、沒機會 Release 時，不會把 key 永久鎖死。
        gate.TryAcquire("key-1", "old", TimeSpan.Zero);
        Assert.True(gate.TryAcquire("key-1", "new", Ttl));
        gate.Release("key-1", "old");
        Assert.False(gate.TryAcquire("key-1", "third", Ttl));
        gate.Release("key-1", "new");

        Assert.True(gate.TryAcquire("key-1", "a", Ttl));
    }

    [Fact]
    public void DifferentKeys_DoNotBlockEachOther()
    {
        IIdempotencyFastGate gate = new InMemoryIdempotencyFastGate();

        Assert.True(gate.TryAcquire("key-1", "a", Ttl));
        Assert.True(gate.TryAcquire("key-2", "a", Ttl));
    }
}
