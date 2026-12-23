using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IPspResultSpool 的記憶體測試道具（正式版是本機檔案，見 FilePspResultSpool）。</summary>
public class InMemoryPspResultSpool : IPspResultSpool
{
    private readonly Dictionary<(Guid, string, string), PspResultSpoolEntry> _entries = new();

    public int Count => _entries.Count;

    public void Append(PspResultSpoolEntry entry)
    {
        if (!_entries.TryAdd((entry.MerchantPublicId, entry.Operation!, entry.IdempotencyKey), entry))
            throw new IOException("Spool already exists");
    }

    public PspResultSpoolEntry? Find(Guid merchantPublicId, string operation, string idempotencyKey) => _entries.GetValueOrDefault((merchantPublicId, operation, idempotencyKey));

    public IReadOnlyList<PspResultSpoolEntry> List() => _entries.Values.OrderBy(e => e.SpooledAt).ToList();

    public void Remove(Guid merchantPublicId, string operation, string idempotencyKey) => _entries.Remove((merchantPublicId, operation, idempotencyKey));
}

/// <summary>模擬資料庫掛了：提交一律失敗。</summary>
public class ThrowingUnitOfWork : IUnitOfWork
{
    public Task SaveChangesAsync() => throw new InvalidOperationException("模擬資料庫無法連線");
}
