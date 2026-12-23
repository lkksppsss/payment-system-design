namespace PaymentSystem.Domain.Abstractions;

public interface IIdempotencyFastGate
{
    bool TryAcquire(string key, string owner, TimeSpan ttl);
    void Release(string key, string owner);
}
