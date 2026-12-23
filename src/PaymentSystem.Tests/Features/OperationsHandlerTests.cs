using Microsoft.Extensions.Logging.Abstractions;

using PaymentSystem.Api.Features.Commands.RunConservationCheck;
using PaymentSystem.Api.Features.Commands.ScanStuckStates;
using PaymentSystem.Api.Features.Commands.SetPayoutGate;
using PaymentSystem.Api.Features.Commands.UnblockMerchantPayouts;
using PaymentSystem.Api.Features.Queries.GetJobHealth;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Operations;
using PaymentSystem.Domain.Outbox;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class RunConservationCheckHandlerTests
{
    private static readonly ConservationReport Clean = new([], 3);

    private readonly InMemoryMerchantRepository _merchants = new();

    private static ConservationFinding Broken(long merchantId, ConservationCheck check = ConservationCheck.ReservationVsPendingPayouts) =>
        new(check, merchantId, "TWD", Expected: 0, Actual: 500);

    private RunConservationCheckHandler CreateHandler(FakeConservationQueries queries, int maxAutoBlocked = 5) =>
        new(queries, _merchants, new NoOpUnitOfWork(), NullLogger<RunConservationCheckHandler>.Instance)
        {
            RecheckDelay = TimeSpan.Zero,
            MaxAutoBlockedMerchants = maxAutoBlocked,
        };

    [Fact]
    public async Task 全部等式成立時什麼都不做_只回報檢查筆數()
    {
        var queries = new FakeConservationQueries(Clean);

        var result = await CreateHandler(queries).Handle(new RunConservationCheckCommand(), CancellationToken.None);

        Assert.Equal(new RunConservationCheckResult(3, 0, 0, false, 0), result);
        Assert.Equal(1, queries.Calls); // 第一輪就乾淨，不必重測
    }

    [Fact]
    public async Task 第一輪不成立但第二輪恢復_判定為並發造成的短暫不等_不關閉商家()
    {
        var merchant = _merchants.Add("商家A");
        var queries = new FakeConservationQueries(new ConservationReport([Broken(merchant.Id)], 3), Clean);

        var result = await CreateHandler(queries).Handle(new RunConservationCheckCommand(), CancellationToken.None);

        Assert.Equal(0, result.ConfirmedFindings);
        Assert.Equal(0, result.MerchantsBlocked);
        Assert.False(merchant.PayoutsBlocked);
        Assert.Equal(2, queries.Calls);
    }

    [Fact]
    public async Task 兩輪都不成立_自動關閉該商家撥款並記下原因()
    {
        var bad = _merchants.Add("有問題的商家");
        var fine = _merchants.Add("正常商家");
        var report = new ConservationReport([Broken(bad.Id)], 3);
        var queries = new FakeConservationQueries(report, report);

        var result = await CreateHandler(queries).Handle(new RunConservationCheckCommand(), CancellationToken.None);

        Assert.Equal(1, result.MerchantsBlocked);
        Assert.True(bad.PayoutsBlocked);
        Assert.Contains("ReservationVsPendingPayouts", bad.PayoutsBlockedReason);
        Assert.False(fine.PayoutsBlocked); // 只關受影響的那一個
    }

    [Fact]
    public async Task 已經關閉的商家不覆蓋第一次關閉的原因()
    {
        var merchant = _merchants.Add("商家A");
        merchant.BlockPayouts("第一次的原因");
        var report = new ConservationReport([Broken(merchant.Id)], 3);

        var result = await CreateHandler(new FakeConservationQueries(report, report)).Handle(new RunConservationCheckCommand(), CancellationToken.None);

        Assert.Equal(0, result.MerchantsBlocked);
        Assert.Equal("第一次的原因", merchant.PayoutsBlockedReason);
    }

    [Fact]
    public async Task 受影響商家超過上限時啟動斷路器_不自動關閉任何商家()
    {
        var merchants = Enumerable.Range(0, 3).Select(i => _merchants.Add($"商家{i}")).ToList();
        var report = new ConservationReport(merchants.Select(m => Broken(m.Id)).ToList(), 10);

        var result = await CreateHandler(new FakeConservationQueries(report, report), maxAutoBlocked: 2)
            .Handle(new RunConservationCheckCommand(), CancellationToken.None);

        Assert.True(result.CircuitBroken);
        Assert.Equal(0, result.MerchantsBlocked);
        Assert.All(merchants, m => Assert.False(m.PayoutsBlocked));
    }

    [Fact]
    public async Task 無法歸屬到商家的不成立只告警_沒有可關的對象()
    {
        var merchant = _merchants.Add("商家A");
        var unattributed = new ConservationFinding(ConservationCheck.SubLedgerMatchesControlAccount, null, "TWD", 1000, 900);
        var report = new ConservationReport([unattributed], 4);

        var result = await CreateHandler(new FakeConservationQueries(report, report)).Handle(new RunConservationCheckCommand(), CancellationToken.None);

        Assert.Equal(1, result.UnattributedFindings);
        Assert.Equal(0, result.MerchantsBlocked);
        Assert.False(merchant.PayoutsBlocked);
    }

    [Fact]
    public async Task 第二輪才出現的新問題不算數_只有兩輪都不成立的才處理()
    {
        var merchant = _merchants.Add("商家A");
        var queries = new FakeConservationQueries(
            new ConservationReport([Broken(merchant.Id, ConservationCheck.ReservationVsPendingPayouts)], 3),
            new ConservationReport([Broken(merchant.Id, ConservationCheck.ReservationWithinBalance)], 3));

        var result = await CreateHandler(queries).Handle(new RunConservationCheckCommand(), CancellationToken.None);

        Assert.Equal(0, result.ConfirmedFindings);
        Assert.False(merchant.PayoutsBlocked);
    }
}

public class UnblockMerchantPayoutsHandlerTests
{
    private readonly InMemoryMerchantRepository _merchants = new();

    private (UnblockMerchantPayoutsHandler Handler, ActorContext Actor) CreateHandler(Actor actor)
    {
        var actorContext = new ActorContext();
        actorContext.Set(actor);
        return (new UnblockMerchantPayoutsHandler(_merchants, actorContext, new NoOpUnitOfWork()), actorContext);
    }

    [Fact]
    public async Task 維運可以重新開放被關閉的商家撥款()
    {
        var merchant = _merchants.Add("商家A");
        merchant.BlockPayouts("守恆檢查不成立");
        var (handler, _) = CreateHandler(new Actor(ActorType.Operator, "ops-1", "已查明是測試資料，確認無誤"));

        var result = await handler.Handle(new UnblockMerchantPayoutsCommand(merchant.PublicId), CancellationToken.None);

        Assert.True(result.Success);
        Assert.False(merchant.PayoutsBlocked);
        Assert.Null(merchant.PayoutsBlockedReason);
    }

    [Theory]
    [InlineData(ActorType.Merchant)]
    [InlineData(ActorType.Job)]
    [InlineData(ActorType.PspWebhook)]
    public async Task 非維運的操作者不能重開_重開一律人工(ActorType type)
    {
        var merchant = _merchants.Add("商家A");
        merchant.BlockPayouts("守恆檢查不成立");
        var (handler, _) = CreateHandler(new Actor(type, "someone"));

        var result = await handler.Handle(new UnblockMerchantPayoutsCommand(merchant.PublicId), CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(merchant.PayoutsBlocked);
    }

    [Fact]
    public async Task 本來就沒被關閉的商家回錯誤()
    {
        var merchant = _merchants.Add("商家A");
        var (handler, _) = CreateHandler(new Actor(ActorType.Operator, "ops-1", "說明"));

        var result = await handler.Handle(new UnblockMerchantPayoutsCommand(merchant.PublicId), CancellationToken.None);

        Assert.False(result.Success);
    }
}

public class SetPayoutGateHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    private static (SetPayoutGateHandler Handler, InMemoryPayoutGate Gate, InMemoryPayoutGateHistoryRepository History) Create(Actor actor, bool gateOpen)
    {
        var gate = new InMemoryPayoutGate();
        if (!gateOpen)
        {
            gate.Close("初始關閉");
        }

        var history = new InMemoryPayoutGateHistoryRepository();
        var actorContext = new ActorContext();
        actorContext.Set(actor);
        return (new SetPayoutGateHandler(gate, history, actorContext, new FixedClock(Now), new NoOpUnitOfWork()), gate, history);
    }

    [Fact]
    public async Task 維運明確開啟撥款_寫稽核並翻開關()
    {
        var (handler, gate, history) = Create(new Actor(ActorType.Operator, "ops-1", "已對齊銀行對帳單"), gateOpen: false);

        var result = await handler.Handle(new SetPayoutGateCommand(Open: true), CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(gate.IsOpen);
        var row = Assert.Single(history.Items);
        Assert.Equal("Closed", row.FromStatus);
        Assert.Equal("Open", row.ToStatus);
        Assert.Equal(AuditReasonCode.PayoutGateOpened, row.ReasonCode);
        Assert.Equal("已對齊銀行對帳單", row.Note);
        Assert.Equal("ops-1", row.ActorId);
    }

    [Fact]
    public async Task 非維運不能開關全域撥款()
    {
        var (handler, gate, history) = Create(Actor.Job("SomeJob"), gateOpen: false);

        var result = await handler.Handle(new SetPayoutGateCommand(Open: true), CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(gate.IsOpen);
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task 已經是目標狀態時不重複寫稽核()
    {
        var (handler, _, history) = Create(new Actor(ActorType.Operator, "ops-1", "說明"), gateOpen: true);

        var result = await handler.Handle(new SetPayoutGateCommand(Open: true), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Empty(history.Items);
    }
}

public class ScanStuckStatesHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    private static StuckStateCounts Counts(int refundsStuck = 0, int payoutsStuck = 0, int over24 = 0, int over72 = 0) =>
        new(PendingRefundsTotal: 2, refundsStuck, PendingPayoutsTotal: 3, payoutsStuck, OpenDiscrepanciesTotal: 4, over24, over72);

    [Fact]
    public async Task 處理中太久的冪等紀錄被視為死亡並刪除_讓重送可以重做()
    {
        var store = new InMemoryIdempotencyStore();
        var stale = PaymentSystem.Domain.Idempotency.IdempotencyRecord.Start(new PaymentSystem.Domain.Idempotency.IdempotencyScope(1, "Capture", "stale-key"), "hash", Now.AddMinutes(-30));
        var fresh = PaymentSystem.Domain.Idempotency.IdempotencyRecord.Start(new PaymentSystem.Domain.Idempotency.IdempotencyScope(1, "Capture", "fresh-key"), "hash", Now.AddMinutes(-1));
        store.TryStart(stale);
        store.TryStart(fresh);

        var handler = new ScanStuckStatesHandler(store, new FakeStuckStateQueries(Counts()), new InMemoryOutboxRepository(), new FixedClock(Now), NullLogger<ScanStuckStatesHandler>.Instance);
        var result = await handler.Handle(new ScanStuckStatesCommand(), CancellationToken.None);

        Assert.Equal(1, result.StaleIdempotencyRemoved);
        Assert.Null(store.Get(new PaymentSystem.Domain.Idempotency.IdempotencyScope(1, "Capture", "stale-key")));
        Assert.NotNull(store.Get(new PaymentSystem.Domain.Idempotency.IdempotencyScope(1, "Capture", "fresh-key")));
    }

    [Fact]
    public async Task 已完成的冪等紀錄不會被清掉_即使很舊()
    {
        var store = new InMemoryIdempotencyStore();
        var done = PaymentSystem.Domain.Idempotency.IdempotencyRecord.Start(new PaymentSystem.Domain.Idempotency.IdempotencyScope(1, "Capture", "done-key"), "hash", Now.AddHours(-5));
        done.Complete("{}");
        store.TryStart(done);

        var handler = new ScanStuckStatesHandler(store, new FakeStuckStateQueries(Counts()), new InMemoryOutboxRepository(), new FixedClock(Now), NullLogger<ScanStuckStatesHandler>.Instance);
        var result = await handler.Handle(new ScanStuckStatesCommand(), CancellationToken.None);

        Assert.Equal(0, result.StaleIdempotencyRemoved);
        Assert.NotNull(store.Get(new PaymentSystem.Domain.Idempotency.IdempotencyScope(1, "Capture", "done-key")));
    }

    [Fact]
    public async Task 每輪輸出包含總筆數與卡住筆數()
    {
        var handler = new ScanStuckStatesHandler(
            new InMemoryIdempotencyStore(), new FakeStuckStateQueries(Counts(refundsStuck: 1, payoutsStuck: 2, over24: 1)),
            new InMemoryOutboxRepository(), new FixedClock(Now), NullLogger<ScanStuckStatesHandler>.Instance);

        var result = await handler.Handle(new ScanStuckStatesCommand(), CancellationToken.None);

        Assert.Equal(2 + 3 + 4, result.Scanned); // Pending 退款＋Pending 撥款＋未處理差異
        Assert.Equal(1 + 2 + 1, result.Found);
    }

    [Fact]
    public async Task Outbox死信與待送筆數也納入每輪輸出()
    {
        var outbox = new InMemoryOutboxRepository();
        outbox.Add(OutboxMessage.Create(1, "payment.captured", "{}", Now.AddMinutes(-40))); // 待送、很老
        var dead = OutboxMessage.Create(2, "payment.captured", "{}", Now.AddDays(-4));
        dead.MarkDead(Now, "超過時間窗");
        outbox.Add(dead);

        var handler = new ScanStuckStatesHandler(
            new InMemoryIdempotencyStore(), new FakeStuckStateQueries(Counts()), outbox, new FixedClock(Now), NullLogger<ScanStuckStatesHandler>.Instance);
        var result = await handler.Handle(new ScanStuckStatesCommand(), CancellationToken.None);

        Assert.Equal(1, result.Outbox.PendingTotal);
        Assert.Equal(1, result.Outbox.DeadTotal);
        Assert.Equal(1, result.Outbox.DeadMerchants);
        Assert.Equal(40 * 60, result.Outbox.OldestPendingAgeSeconds);
        Assert.Equal(2 + 3 + 4 + 1 + 1, result.Scanned);
    }
}

public class JobHeartbeatTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 22, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 超過兩倍排程間隔沒有成功就是過期_以訊號缺席當告警()
    {
        var heartbeat = JobHeartbeat.Seed("Job", expectedIntervalSeconds: 900, Start);

        Assert.False(heartbeat.IsStale(Start.AddSeconds(1800)));  // 剛好兩倍：還不算
        Assert.True(heartbeat.IsStale(Start.AddSeconds(1801)));
    }

    [Fact]
    public void 成功一次就重新計時()
    {
        var heartbeat = JobHeartbeat.Seed("Job", 900, Start);
        heartbeat.RecordSuccess(Start.AddSeconds(1700), scanned: 5, found: 1, handled: 1);

        Assert.False(heartbeat.IsStale(Start.AddSeconds(3000)));
        Assert.Equal(5, heartbeat.LastScanned);
    }

    [Fact]
    public void 連續掃描筆數為0會累計_任何一輪有資料就歸零()
    {
        var heartbeat = JobHeartbeat.Seed("Job", 900, Start);

        heartbeat.RecordSuccess(Start, scanned: 0, found: 0, handled: 0);
        heartbeat.RecordSuccess(Start, scanned: 0, found: 0, handled: 0);
        Assert.Equal(2, heartbeat.ConsecutiveQuietRuns);

        heartbeat.RecordSuccess(Start, scanned: 3, found: 0, handled: 0);
        Assert.Equal(0, heartbeat.ConsecutiveQuietRuns);
    }

    [Fact]
    public async Task 健康度報告_任何一支過期就整體不健康()
    {
        var repo = new InMemoryJobHeartbeatRepository();
        await repo.EnsureSeededAsync("FreshJob", 900, Start.AddMinutes(50));
        await repo.EnsureSeededAsync("StaleJob", 900, Start);
        var handler = new GetJobHealthHandler(repo, new FixedClock(Start.AddMinutes(60)));

        var report = await handler.Handle(new GetJobHealthQuery(), CancellationToken.None);

        Assert.False(report.Healthy);
        Assert.True(report.Jobs.Single(j => j.JobName == "StaleJob").Stale);
        Assert.False(report.Jobs.Single(j => j.JobName == "FreshJob").Stale);
    }
}

public class MerchantPayoutBlockTests
{
    [Fact]
    public void 關閉需要原因()
    {
        var merchant = new Merchant("商家A");

        Assert.Throws<ArgumentException>(() => merchant.BlockPayouts(" "));
    }

    [Fact]
    public void 關閉再重開_狀態與原因都回到初始()
    {
        var merchant = new Merchant("商家A");

        Assert.True(merchant.BlockPayouts("原因"));
        Assert.False(merchant.BlockPayouts("另一個原因")); // 已關閉，不覆蓋
        Assert.Equal("原因", merchant.PayoutsBlockedReason);

        Assert.True(merchant.UnblockPayouts());
        Assert.False(merchant.PayoutsBlocked);
        Assert.Null(merchant.PayoutsBlockedAt);
        Assert.False(merchant.UnblockPayouts()); // 本來就沒關
    }
}
