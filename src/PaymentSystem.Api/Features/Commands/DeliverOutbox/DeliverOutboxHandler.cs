using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Api.Features.Commands.DeliverOutbox;

/// <summary>
/// Outbox 搬運（design/08-stuck-detection-and-outbox-giveup.md §3）。規則在 <see cref="OutboxRetryPolicy"/>：
/// 退避遞增＋jitter、放棄用時間窗而不是次數、區分可重試與不可重試。
///
/// **送出在資料庫交易之外**：網路呼叫不該包在交易裡。送出後才逐筆提交結果，一筆的並發衝突不拖垮同一批其他筆。
/// 多個搬運程序可能撈到同一筆：<c>RowVersion</c> 讓只有一個能更新結果，輸家略過；已經送出的那一次無法收回，
/// 所以是 **at-least-once**，商家要用 event ID 去重（契約要求）。
/// </summary>
public class DeliverOutboxHandler(
    IOutboxRepository outbox,
    IMerchantWebhookClient client,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<DeliverOutboxHandler> logger) : IRequestHandler<DeliverOutboxCommand, DeliverOutboxResult>
{
    public OutboxRetryPolicy Policy { get; init; } = new();

    public int BatchSize { get; init; } = 100;

    /// <summary>抖動用的隨機數來源；測試傳固定值讓結果可預期。</summary>
    public Func<double> Random { get; init; } = System.Random.Shared.NextDouble;

    public async Task<DeliverOutboxResult> Handle(DeliverOutboxCommand request, CancellationToken cancellationToken)
    {
        IReadOnlyList<OutboxMessage> due = await outbox.GetDueAsync(clock.UtcNow, BatchSize);

        int delivered = 0, retrying = 0, dead = 0, skipped = 0;

        foreach (OutboxMessage message in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            WebhookDeliveryResult result = await SendSafelyAsync(message, cancellationToken);
            DateTimeOffset now = clock.UtcNow;

            if (result.Success)
            {
                message.MarkDelivered(now);
            }
            else if (!OutboxRetryPolicy.IsRetryable(result.StatusCode))
            {
                message.MarkDead(now, $"商家端點明確拒收（HTTP {result.StatusCode}），不重送", result.Error);
            }
            else
            {
                DateTimeOffset next = now + Policy.NextDelay(message.AttemptCount + 1, Random());

                if (Policy.WouldExceedWindow(message.WindowStartedAt, next))
                {
                    message.MarkDead(now, $"超過 {Policy.Window.TotalHours:0} 小時時間窗仍無法送達", result.Error);
                }
                else
                {
                    message.RecordFailure(result.Error ?? "unknown", next);
                }
            }

            try
            {
                await unitOfWork.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                await outbox.ReloadAsync(message);
                skipped++;
                continue;
            }

            switch (message.Status)
            {
                case OutboxStatus.Delivered:
                    delivered++;
                    break;
                case OutboxStatus.Dead:
                    dead++;
                    // 不對每筆死信各發一次告警（會淹沒維運），整體趨勢由 Outbox 指標與卡住掃描的彙總負責。
                    logger.LogWarning("Outbox 事件 {EventId}（商家 {MerchantId}，{EventType}）進死信：{Reason}",
                        message.EventId, message.MerchantId, message.EventType, message.DeadReason);
                    break;
                default:
                    retrying++;
                    break;
            }
        }

        return new DeliverOutboxResult(due.Count, delivered, retrying, dead, skipped);
    }

    private async Task<WebhookDeliveryResult> SendSafelyAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        try
        {
            return await client.SendAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 用戶端丟例外（逾時、DNS、連線被拒）＝沒有拿到 HTTP 回應，視為可重試。
            return WebhookDeliveryResult.Failed(null, ex.Message);
        }
    }
}
