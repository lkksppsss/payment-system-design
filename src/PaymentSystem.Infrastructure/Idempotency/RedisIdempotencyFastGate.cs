using PaymentSystem.Domain.Abstractions;

using StackExchange.Redis;

namespace PaymentSystem.Infrastructure.Idempotency;

public class RedisIdempotencyFastGate(IConnectionMultiplexer redis) : IIdempotencyFastGate
{
    private const string KeyPrefix = "idem:";

    public bool TryAcquire(string key, string owner, TimeSpan ttl)
        => redis.GetDatabase().LockTake(KeyPrefix + key, owner, ttl);

    public void Release(string key, string owner)
        => redis.GetDatabase().LockRelease(KeyPrefix + key, owner);
}
