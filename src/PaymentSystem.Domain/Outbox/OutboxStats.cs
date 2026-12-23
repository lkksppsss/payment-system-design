namespace PaymentSystem.Domain.Outbox;

/// <summary>
/// 搬運結果。<see cref="StatusCode"/> 為 null 表示沒有拿到 HTTP 回應（逾時、連線失敗等）。
/// </summary>
public sealed record WebhookDeliveryResult(bool Success, int? StatusCode, string? Error)
{
    public static WebhookDeliveryResult Ok(int statusCode = 200) => new(true, statusCode, null);

    public static WebhookDeliveryResult Failed(int? statusCode, string error) => new(false, statusCode, error);
}

/// <summary>
/// Outbox 的整體指標（design/08-stuck-detection-and-outbox-giveup.md §2：Outbox 用 C，看速率與分布，不對單筆告警）。
/// <paramref name="OldestPendingAgeSeconds"/> 是「最老一筆待送事件的存活時間」——業界看佇列健康度最常用的指標
/// （如 SQS 的 ApproximateAgeOfOldestMessage）：商家端點壞掉時，它會單調上升。
/// </summary>
public sealed record OutboxStats(int PendingTotal, int DeadTotal, int DeadMerchants, long OldestPendingAgeSeconds, int RetryingTotal);
