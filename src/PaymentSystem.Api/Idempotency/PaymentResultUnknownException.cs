namespace PaymentSystem.Api.Idempotency;

/// <summary>
/// 未能確認授權結果。只允許同鍵查證，禁止改鍵重新送出。
/// </summary>
public class PaymentResultUnknownException(string key, Exception inner)
    : InvalidOperationException($"付款結果確認中，請不要重建訂單，用同一把 key 重送或稍後查詢。", inner)
{
    public string Key { get; } = key;

    /// <summary>建議商家多久後再試（秒）。假設值：補寫排程每分鐘一輪，留一點餘裕。</summary>
    public const int RetryAfterSeconds = 60;
}
