using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IOutboxRepository 的記憶體測試道具；Add 立刻生效並指派 Id（模擬 IDENTITY）。</summary>
public class InMemoryOutboxRepository : IOutboxRepository
{
    private readonly IdentitySequence _identity = new();

    public List<OutboxMessage> Items { get; } = new();

    public void Add(OutboxMessage message)
    {
        _identity.AssignIfUnset(message);
        Items.Add(message);
    }

    public void Discard(OutboxMessage message) => Items.Remove(message);

    public Task<IReadOnlyList<OutboxMessage>> GetDueAsync(DateTimeOffset now, int take) =>
        Task.FromResult<IReadOnlyList<OutboxMessage>>(Items
            .Where(m => m.Status == OutboxStatus.Pending && m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt).ThenBy(m => m.Id)
            .Take(take).ToList());

    public Task<OutboxMessage?> GetByEventIdAsync(Guid eventId) => Task.FromResult(Items.FirstOrDefault(m => m.EventId == eventId));

    public Task<IReadOnlyList<OutboxMessage>> GetForMerchantAfterAsync(long merchantId, long afterId, int take) =>
        Task.FromResult<IReadOnlyList<OutboxMessage>>(Items
            .Where(m => m.MerchantId == merchantId && m.Id > afterId)
            .OrderBy(m => m.Id).Take(take).ToList());

    public Task<IReadOnlyList<OutboxMessage>> GetDeadForMerchantAsync(long merchantId) =>
        Task.FromResult<IReadOnlyList<OutboxMessage>>(Items
            .Where(m => m.MerchantId == merchantId && m.Status == OutboxStatus.Dead).OrderBy(m => m.Id).ToList());

    public Task<OutboxStats> GetStatsAsync(DateTimeOffset now)
    {
        var pending = Items.Where(m => m.Status == OutboxStatus.Pending).ToList();
        var dead = Items.Where(m => m.Status == OutboxStatus.Dead).ToList();
        long oldest = pending.Count == 0 ? 0 : (long)(now - pending.Min(m => m.CreatedAt)).TotalSeconds;
        return Task.FromResult(new OutboxStats(
            pending.Count, dead.Count, dead.Select(m => m.MerchantId).Distinct().Count(), oldest, pending.Count(m => m.AttemptCount > 0)));
    }

    public Task ReloadAsync(OutboxMessage message) => Task.CompletedTask;
}

/// <summary>可程式化的商家端點：依序回傳預先排好的結果，超出就一直回最後一個。</summary>
public class FakeMerchantWebhookClient(params WebhookDeliveryResult[] results) : IMerchantWebhookClient
{
    private int _calls;

    public int Calls => _calls;

    public Task<WebhookDeliveryResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        int index = Math.Min(_calls, results.Length - 1);
        _calls++;
        return Task.FromResult(results[index]);
    }
}

/// <summary>一送就丟例外的端點（模擬逾時／連線被拒）。</summary>
public class ThrowingMerchantWebhookClient : IMerchantWebhookClient
{
    public Task<WebhookDeliveryResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken) =>
        throw new HttpRequestException("connection refused");
}
