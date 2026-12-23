using PaymentSystem.Tests.TestKit;
using Xunit;

namespace PaymentSystem.Tests.Prototypes;

public class IdempotencyRaceTests
{
    // 兩個並發呼叫同一個 key，只有一個能搶到
    [Fact]
    public void ConcurrentCallsWithSameKey_OnlyOneSucceeds()
    {
        var barrier = new Barrier(participantCount: 2);
        var store = new FakeIdempotencyStore();
        var results = new bool[2];
        var t1 = new Thread(() =>
        {
            barrier.SignalAndWait(); // 卡住,等另一條也呼叫這行
                                     // 兩條 thread 幾乎同時執行到這一行之後
            results[0] = store.TrySetNx("key");
        });

        var t2 = new Thread(() =>
        {
            barrier.SignalAndWait();
            results[1] = store.TrySetNx("key");
        });

        t1.Start();
        t2.Start();
        t1.Join();
        t2.Join();

        Assert.True(results.Count(r => r) == 1);
    }

    // 先查後寫的天真版本：兩個並發呼叫同一個 key，會兩個都搶到（ADR-003 要擋的就是這個）
    [Fact]
    public void ConcurrentCallsWithSameKey_NaiveStore_BothSucceed()
    {
        var barrier = new Barrier(participantCount: 2);
        var store = new NaiveIdempotencyStore();
        var results = new bool[2];
        var t1 = new Thread(() =>
        {
            barrier.SignalAndWait(); // 卡住,等另一條也呼叫這行
                                     // 兩條 thread 幾乎同時執行到這一行之後
            results[0] = store.TrySetNx("key");
        });

        var t2 = new Thread(() =>
        {
            barrier.SignalAndWait();
            results[1] = store.TrySetNx("key");
        });

        t1.Start();
        t2.Start();
        t1.Join();
        t2.Join();

        Assert.True(results.Count(r => r) == 2);
    }
}
