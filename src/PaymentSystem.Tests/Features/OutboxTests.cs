using Microsoft.Extensions.Logging.Abstractions;

using PaymentSystem.Api.Features.Commands.DeliverOutbox;
using PaymentSystem.Api.Features.Commands.ReplayOutbox;
using PaymentSystem.Api.Features.Queries.GetMerchantEvents;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Outbox;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class OutboxRetryPolicyTests
{
    private readonly OutboxRetryPolicy _policy = new();

    [Fact]
    public void 退避間隔逐次加倍_封頂()
    {
        // random01 = 0.5 → 不偏移
        Assert.Equal(TimeSpan.FromSeconds(30), _policy.NextDelay(1, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(60), _policy.NextDelay(2, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(120), _policy.NextDelay(3, 0.5));
        Assert.Equal(TimeSpan.FromHours(1), _policy.NextDelay(20, 0.5)); // 封頂 1 小時
    }

    [Fact]
    public void 加隨機抖動_上下各20百分比()
    {
        Assert.Equal(TimeSpan.FromSeconds(24), _policy.NextDelay(1, 0.0));  // −20%
        Assert.Equal(TimeSpan.FromSeconds(36), _policy.NextDelay(1, 1.0));  // +20%
    }

    [Fact]
    public void 放棄用時間窗不用次數_同樣的重試次數在窗內就不放棄()
    {
        DateTimeOffset start = new(2026, 10, 22, 0, 0, 0, TimeSpan.Zero);

        // 「5 次」約 31 分鐘就放棄會擋不住商家發版；時間窗 72 小時涵蓋小時級停機。
        Assert.False(_policy.WouldExceedWindow(start, start.AddMinutes(31)));
        Assert.False(_policy.WouldExceedWindow(start, start.AddHours(72)));
        Assert.True(_policy.WouldExceedWindow(start, start.AddHours(72).AddSeconds(1)));
    }

    [Theory]
    [InlineData(null, true)]   // 沒有 HTTP 回應（逾時、連線失敗）
    [InlineData(500, true)]
    [InlineData(503, true)]
    [InlineData(429, true)]
    [InlineData(408, true)]
    [InlineData(400, false)]   // 商家明確拒收
    [InlineData(401, false)]
    [InlineData(404, false)]
    [InlineData(410, false)]
    public void 區分可重試與不可重試(int? statusCode, bool retryable)
    {
        Assert.Equal(retryable, OutboxRetryPolicy.IsRetryable(statusCode));
    }
}

public class OutboxMessageTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 22, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 事件帶穩定EventId_重放後不變()
    {
        var message = OutboxMessage.Create(1, "payment.captured", "{}", T0);
        Guid eventId = message.EventId;

        message.MarkDead(T0.AddHours(80), "超過時間窗");
        message.Replay(T0.AddHours(81));

        Assert.Equal(eventId, message.EventId);
    }

    [Fact]
    public void 重放後次數歸零且時間窗重新起算_否則一重放就立刻又超過窗()
    {
        var message = OutboxMessage.Create(1, "payment.captured", "{}", T0);
        message.RecordFailure("x", T0.AddMinutes(1));
        message.MarkDead(T0.AddHours(80), "超過時間窗");

        Assert.True(message.Replay(T0.AddHours(81)));

        Assert.Equal(OutboxStatus.Pending, message.Status);
        Assert.Equal(0, message.AttemptCount);
        Assert.Equal(T0.AddHours(81), message.WindowStartedAt);
        Assert.Equal(T0.AddHours(81), message.NextAttemptAt);
        Assert.Null(message.DeadAt);
    }

    [Fact]
    public void 只有死信能重放()
    {
        var pending = OutboxMessage.Create(1, "payment.captured", "{}", T0);
        var delivered = OutboxMessage.Create(1, "payment.captured", "{}", T0);
        delivered.MarkDelivered(T0);

        Assert.False(pending.Replay(T0));
        Assert.False(delivered.Replay(T0));
    }
}

public class DeliverOutboxHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    private static DeliverOutboxHandler CreateHandler(InMemoryOutboxRepository repo, IMerchantWebhookClient client) =>
        new(repo, client, new NoOpUnitOfWork(), new FixedClock(Now), NullLogger<DeliverOutboxHandler>.Instance)
        {
            Random = () => 0.5, // 不偏移，讓退避時間可預期
        };

    private static InMemoryOutboxRepository RepoWith(out OutboxMessage message, DateTimeOffset? createdAt = null)
    {
        var repo = new InMemoryOutboxRepository();
        message = OutboxMessage.Create(1, "payment.captured", "{}", createdAt ?? Now.AddMinutes(-1));
        repo.Add(message);
        return repo;
    }

    [Fact]
    public async Task 送達成功標成Delivered()
    {
        var repo = RepoWith(out var message);

        var result = await CreateHandler(repo, new FakeMerchantWebhookClient(WebhookDeliveryResult.Ok())).Handle(new DeliverOutboxCommand(), CancellationToken.None);

        Assert.Equal(1, result.Delivered);
        Assert.Equal(OutboxStatus.Delivered, message.Status);
    }

    [Fact]
    public async Task 商家端點壞了_排下次重送_不放棄()
    {
        var repo = RepoWith(out var message);

        var result = await CreateHandler(repo, new FakeMerchantWebhookClient(WebhookDeliveryResult.Failed(503, "unavailable")))
            .Handle(new DeliverOutboxCommand(), CancellationToken.None);

        Assert.Equal(1, result.Retrying);
        Assert.Equal(OutboxStatus.Pending, message.Status);
        Assert.Equal(1, message.AttemptCount);
        Assert.Equal(Now.AddSeconds(30), message.NextAttemptAt);
    }

    [Fact]
    public async Task 用戶端丟例外視為可重試_不讓整批倒掉()
    {
        var repo = RepoWith(out var message);

        var result = await CreateHandler(repo, new ThrowingMerchantWebhookClient()).Handle(new DeliverOutboxCommand(), CancellationToken.None);

        Assert.Equal(1, result.Retrying);
        Assert.Equal(OutboxStatus.Pending, message.Status);
        Assert.Contains("connection refused", message.LastError);
    }

    [Fact]
    public async Task 商家明確拒收_直接進死信_不盲目重送()
    {
        var repo = RepoWith(out var message);

        var result = await CreateHandler(repo, new FakeMerchantWebhookClient(WebhookDeliveryResult.Failed(400, "bad request")))
            .Handle(new DeliverOutboxCommand(), CancellationToken.None);

        Assert.Equal(1, result.Dead);
        Assert.Equal(OutboxStatus.Dead, message.Status);
        Assert.Contains("400", message.DeadReason);
    }

    [Fact]
    public async Task 超過時間窗仍失敗就放棄進死信()
    {
        var repo = RepoWith(out var message, createdAt: Now.AddHours(-73)); // 窗口起點已是 73 小時前

        var result = await CreateHandler(repo, new FakeMerchantWebhookClient(WebhookDeliveryResult.Failed(503, "unavailable")))
            .Handle(new DeliverOutboxCommand(), CancellationToken.None);

        Assert.Equal(1, result.Dead);
        Assert.Equal(OutboxStatus.Dead, message.Status);
        Assert.Contains("時間窗", message.DeadReason);
    }

    [Fact]
    public async Task 還沒到重送時間的不處理()
    {
        var repo = RepoWith(out var message);
        message.RecordFailure("x", Now.AddMinutes(10));
        var client = new FakeMerchantWebhookClient(WebhookDeliveryResult.Ok());

        var result = await CreateHandler(repo, client).Handle(new DeliverOutboxCommand(), CancellationToken.None);

        Assert.Equal(0, result.Due);
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task 死信不會被搬運程序重複撈到()
    {
        var repo = RepoWith(out var message);
        message.MarkDead(Now, "測試");
        var client = new FakeMerchantWebhookClient(WebhookDeliveryResult.Ok());

        var result = await CreateHandler(repo, client).Handle(new DeliverOutboxCommand(), CancellationToken.None);

        Assert.Equal(0, result.Due);
        Assert.Equal(0, client.Calls);
    }
}

public class ReplayOutboxHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryMerchantRepository _merchants = new();
    private readonly InMemoryOutboxRepository _outbox = new();

    private ReplayOutboxHandler CreateHandler(Actor actor)
    {
        var actorContext = new ActorContext();
        actorContext.Set(actor);
        return new ReplayOutboxHandler(_outbox, _merchants, actorContext, new NoOpUnitOfWork(), new FixedClock(Now), NullLogger<ReplayOutboxHandler>.Instance);
    }

    private OutboxMessage AddDead(long merchantId)
    {
        var message = OutboxMessage.Create(merchantId, "payment.captured", "{}", Now.AddDays(-4));
        message.MarkDead(Now.AddDays(-1), "超過時間窗");
        _outbox.Add(message);
        return message;
    }

    [Fact]
    public async Task 維運可以重放單一死信()
    {
        var message = AddDead(1);

        var result = await CreateHandler(new Actor(ActorType.Operator, "ops-1", "商家已恢復，補送"))
            .Handle(new ReplayOutboxCommand(message.EventId, null), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, result.Replayed);
        Assert.Equal(OutboxStatus.Pending, message.Status);
    }

    [Fact]
    public async Task 維運可以一次重放某商家的全部死信_不動其他商家()
    {
        var merchantA = _merchants.Add("A");
        var merchantB = _merchants.Add("B");
        var a1 = AddDead(merchantA.Id);
        var a2 = AddDead(merchantA.Id);
        var b1 = AddDead(merchantB.Id);

        var result = await CreateHandler(new Actor(ActorType.Operator, "ops-1", "A 商家發版完成"))
            .Handle(new ReplayOutboxCommand(null, merchantA.PublicId), CancellationToken.None);

        Assert.Equal(2, result.Replayed);
        Assert.Equal(OutboxStatus.Pending, a1.Status);
        Assert.Equal(OutboxStatus.Pending, a2.Status);
        Assert.Equal(OutboxStatus.Dead, b1.Status);
    }

    [Fact]
    public async Task 非維運不能重放()
    {
        var message = AddDead(1);

        var result = await CreateHandler(new Actor(ActorType.Merchant, "m-1"))
            .Handle(new ReplayOutboxCommand(message.EventId, null), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(OutboxStatus.Dead, message.Status);
    }

    [Fact]
    public async Task 兩個目標都給或都不給都拒絕()
    {
        var handler = CreateHandler(new Actor(ActorType.Operator, "ops-1", "說明"));

        Assert.False((await handler.Handle(new ReplayOutboxCommand(null, null), CancellationToken.None)).Success);
        Assert.False((await handler.Handle(new ReplayOutboxCommand(Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None)).Success);
    }
}

public class GetMerchantEventsHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryMerchantRepository _merchants = new();
    private readonly InMemoryOutboxRepository _outbox = new();

    [Fact]
    public async Task 游標分頁_不漏不重複_且不分送達狀態都回()
    {
        var merchant = _merchants.Add("A");
        var other = _merchants.Add("B");
        for (int i = 0; i < 5; i++)
        {
            var m = OutboxMessage.Create(merchant.Id, "payment.captured", "{}", Now);
            if (i == 1) { m.MarkDelivered(Now); }
            if (i == 3) { m.MarkDead(Now, "x"); }
            _outbox.Add(m);
            _outbox.Add(OutboxMessage.Create(other.Id, "payment.captured", "{}", Now)); // 別的商家的，不該出現
        }

        var handler = new GetMerchantEventsHandler(_merchants, _outbox);

        var page1 = await handler.Handle(new GetMerchantEventsQuery(merchant.PublicId, 0, 2), CancellationToken.None);
        Assert.NotNull(page1);
        Assert.Equal(2, page1.Events.Count);
        Assert.True(page1.HasMore);

        var page2 = await handler.Handle(new GetMerchantEventsQuery(merchant.PublicId, page1.NextCursor, 2), CancellationToken.None);
        var page3 = await handler.Handle(new GetMerchantEventsQuery(merchant.PublicId, page2!.NextCursor, 2), CancellationToken.None);

        var all = page1.Events.Concat(page2.Events).Concat(page3!.Events).ToList();
        Assert.Equal(5, all.Count);
        Assert.Equal(5, all.Select(e => e.EventId).Distinct().Count());
        Assert.False(page3.HasMore);
        Assert.Contains(all, e => e.DeliveryStatus == "Delivered");
        Assert.Contains(all, e => e.DeliveryStatus == "Dead");

        // 沒有更多時游標原地不動，商家下次還是從這裡接著拉。
        var empty = await handler.Handle(new GetMerchantEventsQuery(merchant.PublicId, page3.NextCursor, 2), CancellationToken.None);
        Assert.Empty(empty!.Events);
        Assert.Equal(page3.NextCursor, empty.NextCursor);
    }

    [Fact]
    public async Task 找不到商家回null()
    {
        var handler = new GetMerchantEventsHandler(_merchants, _outbox);

        Assert.Null(await handler.Handle(new GetMerchantEventsQuery(Guid.NewGuid(), 0, 10), CancellationToken.None));
    }
}
