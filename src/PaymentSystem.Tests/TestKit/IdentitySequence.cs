namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// 模擬 SQL Server 的 bigint IDENTITY（2026-10-21 ID 策略遷移）：實體的 <c>Id</c> 是 <c>private set</c>、
/// 存檔前為 0，由資料庫在 INSERT 時指派。記憶體測試道具在第一次 Add／Save 新實體時用這個序列指派遞增 Id。
/// **用反射設定 private setter，只放在測試道具裡**——Domain 不為測試開後門（沒有 InternalsVisibleTo、沒有 public setter）。
/// </summary>
public sealed class IdentitySequence
{
    private long _last;

    /// <summary>實體的 Id 還是 0（尚未「存檔」）才指派下一個；已有 Id 就不動（模擬 IDENTITY 只在 INSERT 時產生）。</summary>
    public void AssignIfUnset(object entity)
    {
        long current = (long)Get(entity, "Id")!;
        if (current != 0)
        {
            return;
        }

        Set(entity, "Id", Interlocked.Increment(ref _last));
    }

    /// <summary>模擬 EF 依導覽屬性回填外鍵（例如 LedgerEntry.TransactionId）。</summary>
    public static void SetProperty(object entity, string propertyName, object? value) => Set(entity, propertyName, value);

    private static object? Get(object entity, string name) => entity.GetType().GetProperty(name)!.GetValue(entity);

    private static void Set(object entity, string name, object? value) =>
        entity.GetType().GetProperty(name)!.GetSetMethod(nonPublic: true)!.Invoke(entity, [value]);
}
