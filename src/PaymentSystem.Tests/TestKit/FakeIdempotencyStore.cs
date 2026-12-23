using System.Collections.Concurrent;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// 模擬 Redis SETNX 的假 store（測試用，非真 Redis）。
/// 對應 ADR-003：SETNX 原子佔位——同一個 key 只有第一個呼叫者能搶到。


/// </summary>
public class FakeIdempotencyStore
{
    private readonly ConcurrentDictionary<string, byte> _keys = new();

    /// <summary>
    /// 對應 Redis SETNX：key 不存在就設值並回傳 true；已存在回傳 false。
    /// ConcurrentDictionary.TryAdd 本身是原子操作，這一行就是 ADR-003 要驗證的機制本體。
    /// </summary>
    public bool TrySetNx(string key) => _keys.TryAdd(key, 0);
}
