using System.Collections.Concurrent;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// ADR-003 放棄的「先查後寫」設計，刻意留著當對照組（測試用，不是正式產品程式碼）。
/// 檢查 key 存不存在、跟真的寫入 key，是分開的兩步——這就是 ADR-003 判定有競態的原因。
///
/// 中間故意留了一個小延遲，把「查」跟「寫」之間的競態視窗撐大到穩定可重現，
/// 不用靠運氣去撞出競態（真的用兩個 thread 打，視窗太小時大機率不會真的撞上）。
/// </summary>
public class NaiveIdempotencyStore
{
    private readonly ConcurrentDictionary<string, byte> _keys = new();

    public bool TrySetNx(string key)
    {
        if (_keys.ContainsKey(key))
        {
            return false;
        }

        // 故意留下的競態視窗：另一條 thread 有機會在這段時間內
        // 也通過上面的 ContainsKey 檢查，因為這裡還沒真的寫入。
        Thread.Sleep(10);

        _keys[key] = 0;
        return true;
    }
}
