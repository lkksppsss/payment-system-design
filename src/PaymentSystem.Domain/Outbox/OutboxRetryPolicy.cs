namespace PaymentSystem.Domain.Outbox;

/// <summary>
/// 重送與放棄的規則（design/08-stuck-detection-and-outbox-giveup.md §3）。純函式，可單獨測試。
///
/// - **退避遞增**：<c>BaseDelay × 2^(已嘗試次數−1)</c>，封頂 <see cref="MaxDelay"/>。
/// - **加隨機抖動（jitter）**：商家端點恢復的那一刻，積壓的重送若全在整點一起打過去，會再把剛恢復的商家打倒。
/// - **放棄用時間窗，不用次數**：商家故障（發版、機房、假日）以小時計，「5 次」約半小時就放棄，擋不住。
///   時間窗 72 小時是**假設值**（Stripe 公開做法約 3 天可供對照），可逆成本便宜，不需要現在精算。
/// - **區分可重試與不可重試**：timeout／連線失敗／5xx／408／425／429 重送；其他 4xx 代表商家明確拒收，
///   盲目重送沒有意義，直接進死信等人處理。這條分類是假設——商家發版中暫時回 404 也有可能，
///   進了死信維運可以重放，所以放在「寧可早進死信」這一側。
/// </summary>
public sealed class OutboxRetryPolicy
{
    public TimeSpan Window { get; init; } = TimeSpan.FromHours(72);

    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromHours(1);

    /// <summary>抖動幅度：延遲在 ±20% 之間隨機。</summary>
    public double JitterRatio { get; init; } = 0.2;

    /// <param name="attemptsSoFar">包含這次剛失敗的嘗試次數（≥ 1）。</param>
    /// <param name="random01">0 到 1 之間的隨機數；測試傳固定值。</param>
    public TimeSpan NextDelay(int attemptsSoFar, double random01)
    {
        int exponent = Math.Clamp(attemptsSoFar - 1, 0, 30);
        double seconds = Math.Min(BaseDelay.TotalSeconds * Math.Pow(2, exponent), MaxDelay.TotalSeconds);

        // random01 = 0.5 → 不偏移；0 → −JitterRatio；1 → +JitterRatio。
        double jitter = 1 + (random01 * 2 - 1) * JitterRatio;
        return TimeSpan.FromSeconds(seconds * jitter);
    }

    /// <summary>下一次重送的時間點已經超過時間窗，就不再排了——放棄。</summary>
    public bool WouldExceedWindow(DateTimeOffset windowStartedAt, DateTimeOffset nextAttemptAt) =>
        nextAttemptAt - windowStartedAt > Window;

    public static bool IsRetryable(int? statusCode) => statusCode switch
    {
        null => true,                    // 逾時、連線失敗、DNS 失敗等：沒有拿到 HTTP 回應
        >= 500 => true,
        408 or 425 or 429 => true,
        >= 400 => false,                 // 其他 4xx：商家明確拒收
        _ => true,                       // 1xx／3xx：不是成功也不是明確拒收，保守重送
    };
}
