using System.Collections.Concurrent;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// IIdempotencyStore 的記憶體測試道具。
/// <see cref="TryStart"/> 用 <c>ConcurrentDictionary.TryAdd</c> 模擬主鍵衝突的原子佔位語意
/// ——跟 FakeIdempotencyStore 原型時驗證的 SETNX 是同一回事。
/// </summary>
public class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly ConcurrentDictionary<IdempotencyScope, IdempotencyRecord> _records = new();

    public IdempotencyRecord? Get(IdempotencyScope key)
        => _records.TryGetValue(key, out var record) ? record : null;

    public bool HasLegacyKey(string key) => false;

    public bool TryStart(IdempotencyRecord record) => _records.TryAdd(new IdempotencyScope(record.MerchantId, record.Operation, record.Key), record);

    public void MarkCompleted(IdempotencyRecord record, string? responseBody)
        => record.Complete(responseBody);

    public int RemoveStaleInProgress(DateTimeOffset createdBefore)
    {
        var stale = _records
            .Where(kv => kv.Key.Operation != IdempotencyOperations.Authorize && kv.Value.Status == PaymentSystem.Domain.Idempotency.IdempotencyStatus.InProgress && kv.Value.CreatedAt <= createdBefore)
            .Select(kv => kv.Key).ToList();
        foreach (var key in stale)
        {
            _records.TryRemove(key, out _);
        }
        return stale.Count;
    }

    public int RemoveExpired(DateTimeOffset now)
    {
        var expired = _records.Where(kv => kv.Value.IsExpired(now)).Select(kv => kv.Key).ToList();
        foreach (var key in expired)
        {
            _records.TryRemove(key, out _);
        }
        return expired.Count;
    }

    /// <summary>
    /// 記憶體道具沒有真的 `RowVersion` 概念（那是 EF Core 產生的資料庫層機制），
    /// 這裡只模擬「原地重置成功」——併發競態的真正驗證留給 DB 層的 prototype 測試，
    /// 跟 <see cref="InMemoryPaymentRepository.ReloadAsync"/> 是 no-op 同一個道理。
    /// </summary>
    public bool TryRestart(IdempotencyRecord record, string requestHash, DateTimeOffset now)
    {
        record.Restart(requestHash, now);
        return true;
    }
}
