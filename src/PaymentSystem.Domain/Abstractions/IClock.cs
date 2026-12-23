namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// 讓時間變成可注入的相依。冪等 TTL、對帳日切、爭議期都依賴「現在幾點」，
/// 直接寫 <c>DateTimeOffset.UtcNow</c> 的話這些規則全部測不了（也不能測「TTL 剛好過期那一刻」）。
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
