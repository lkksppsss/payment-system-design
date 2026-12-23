using System.Collections.Concurrent;

using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Infrastructure.Idempotency;

public sealed class InMemoryIdempotencyFastGate : IIdempotencyFastGate
{
    private readonly ConcurrentDictionary<string, (string Owner, DateTimeOffset Until)> _held = new();

    public bool TryAcquire(string key, string owner, TimeSpan ttl)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in _held)
            if (entry.Value.Until <= now) _held.TryRemove(entry);
        return _held.TryAdd(key, (owner, now.Add(ttl)));
    }

    public void Release(string key, string owner)
    {
        if (_held.TryGetValue(key, out var lease) && lease.Owner == owner)
            _held.TryRemove(new KeyValuePair<string, (string, DateTimeOffset)>(key, lease));
    }
}
