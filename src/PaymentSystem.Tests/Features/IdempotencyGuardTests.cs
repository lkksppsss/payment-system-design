using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

/// <summary>
/// 冪等第二層（DB request log）的四條路徑驗收，對應 ADR-003 的決策段落。
/// **第四條（處理中）是 2026-09-11 架構檢視補上的**——重整前只有「key 存在／不存在」兩態，
/// 分不出「做完了但回應沒送出」跟「搶到位子就掛了」，後者若回成功
/// 就是對一筆從未發生的交易回報成功。
/// </summary>
public class IdempotencyGuardTests
{
    private static IdempotencyScope Scope(string key) => new(1, IdempotencyOperations.Capture, key);

    private record TestCommand(string IdempotencyKey, long AmountMinorUnit);

    private record TestResponse(bool Success, string? Message);

    private static readonly DateTimeOffset Now = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);

    private static (IdempotencyGuard guard, InMemoryIdempotencyStore store, FixedClock clock) BuildSut()
    {
        var store = new InMemoryIdempotencyStore();
        var clock = new FixedClock(Now);
        return (new IdempotencyGuard(store, clock), store, clock);
    }

    // 路徑 1：key 沒來過 → 回 null（照常往下做），並佔好位子
    [Fact]
    public void FirstRequest_ReturnsNullAndStartsRecord()
    {
        var (guard, store, _) = BuildSut();
        var command = new TestCommand("key-1", 1000);

        TestResponse? replay = guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);

        Assert.Null(replay);
        Assert.Equal(IdempotencyStatus.InProgress, store.Get(Scope("key-1"))!.Status);
    }

    // 路徑 3：同 key 同參數、已完成 → 重播原始回應
    [Fact]
    public void SameKeySameRequest_AfterCompletion_ReplaysOriginalResponse()
    {
        var (guard, _, _) = BuildSut();
        var command = new TestCommand("key-1", 1000);

        guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);
        guard.Complete(Scope(command.IdempotencyKey), new TestResponse(true, "done"));

        TestResponse? replay = guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);

        Assert.NotNull(replay);
        Assert.True(replay!.Success);
        Assert.Equal("done", replay.Message);
    }

    // 路徑 2：同 key 不同參數 → 擋掉，要求換 key
    [Fact]
    public void SameKeyDifferentRequest_Throws()
    {
        var (guard, _, _) = BuildSut();
        var original = new TestCommand("key-1", 1000);

        guard.CheckOrStart<TestResponse>(Scope(original.IdempotencyKey), original);
        guard.Complete(Scope(original.IdempotencyKey), new TestResponse(true, "done"));

        // 商家改了金額卻沿用同一個 key
        var changed = new TestCommand("key-1", 2000);
        Assert.Throws<IdempotencyKeyReusedException>(() =>
            guard.CheckOrStart<TestResponse>(Scope(changed.IdempotencyKey), changed));
    }

    // 路徑 4：佔位了但沒做完（process 在回應送出前掛掉）→ 丟例外，不能回成功也不能重做
    [Fact]
    public void SameKeyWhileInProgress_Throws()
    {
        var (guard, _, _) = BuildSut();
        var command = new TestCommand("key-1", 1000);

        guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command); // 佔位後就「掛掉」，沒有 Complete

        Assert.Throws<RequestInProgressException>(() =>
            guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command));
    }

    // 失敗的結果也要記下來重播——重送不該重跑一次
    [Fact]
    public void FailedResult_IsAlsoReplayed()
    {
        var (guard, _, _) = BuildSut();
        var command = new TestCommand("key-1", 1000);

        guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);
        guard.Complete(Scope(command.IdempotencyKey), new TestResponse(false, "Cannot capture from status Captured"));

        TestResponse? replay = guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);

        Assert.NotNull(replay);
        Assert.False(replay!.Success);
    }

    // 2026-09-14：過期就當它不存在，不必等背景清理批次先把那一列實際刪掉——
    // lazy expiration 讓正確性不再依賴排程的執行時機。
    [Fact]
    public void AfterTtlExpires_SameKeyIsReusable_EvenBeforeCleanupBatchRuns()
    {
        var (guard, store, clock) = BuildSut();
        var command = new TestCommand("key-1", 1000);

        guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);
        guard.Complete(Scope(command.IdempotencyKey), new TestResponse(true, "done"));

        clock.Advance(IdempotencyRecord.DefaultTtl + TimeSpan.FromMinutes(1));

        // 清理批次完全沒跑，舊記錄的物理列還在資料庫——但 CheckOrStart 自己就會判斷過期。
        TestResponse? result = guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);

        Assert.Null(result); // 不是重播，是全新請求，照常往下處理
        Assert.Equal(IdempotencyStatus.InProgress, store.Get(Scope("key-1"))!.Status); // 原地重置成新一輪
    }

    // 這正是先前的問題：process 在 Complete 前掛掉，舊行為下這把 key 會永遠卡死
    // （CheckOrStart 只看 Status，從不看 IsExpired）。現在 TTL 一到，照樣能重新使用。
    [Fact]
    public void StuckInProgressRecord_BecomesReusable_AfterTtlExpires()
    {
        var (guard, _, clock) = BuildSut();
        var command = new TestCommand("key-1", 1000);

        guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command); // 佔位後「掛掉」，沒有 Complete

        clock.Advance(IdempotencyRecord.DefaultTtl + TimeSpan.FromMinutes(1));

        TestResponse? result = guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);

        Assert.Null(result);
    }

    // 清理批次現在單純是儲存空間清潔工——只影響物理列還在不在，不影響上面兩個測試的正確性。
    [Fact]
    public void RemoveExpired_StillPhysicallyDeletesTheRow()
    {
        var (guard, store, clock) = BuildSut();
        var command = new TestCommand("key-1", 1000);

        guard.CheckOrStart<TestResponse>(Scope(command.IdempotencyKey), command);
        guard.Complete(Scope(command.IdempotencyKey), new TestResponse(true, "done"));

        clock.Advance(IdempotencyRecord.DefaultTtl + TimeSpan.FromMinutes(1));

        Assert.Equal(1, store.RemoveExpired(clock.UtcNow));
        Assert.Null(store.Get(Scope("key-1")));
    }

    [Fact]
    public void SameKeyAcrossMerchantsAndOperations_ReplaysIndependently()
    {
        var (guard, _, _) = BuildSut();
        var command = new TestCommand("shared", 100);
        var scopes = new[] { new IdempotencyScope(1, "Capture", "shared"),
            new IdempotencyScope(2, "Capture", "shared"), new IdempotencyScope(1, "Refund", "shared") };
        foreach (var scope in scopes)
        {
            Assert.Null(guard.CheckOrStart<TestResponse>(scope, command));
            guard.Complete(scope, new TestResponse(true, $"{scope.MerchantId}:{scope.Operation}"));
        }
        foreach (var scope in scopes)
            Assert.Equal($"{scope.MerchantId}:{scope.Operation}", guard.CheckOrStart<TestResponse>(scope, command)!.Message);
    }
}
