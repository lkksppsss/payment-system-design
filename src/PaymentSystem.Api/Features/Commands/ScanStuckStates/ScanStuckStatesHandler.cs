using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Operations;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Api.Features.Commands.ScanStuckStates;

/// <summary>
/// 卡住狀態掃描（design/08-stuck-detection-and-outbox-giveup.md §2）。**撈出後先自癒，不能自癒的才告警；
/// 人工覆核佇列沒有自動處置，只催人**：
///
/// | 項目 | 這裡做什麼 |
/// |---|---|
/// | 冪等 <c>InProgress</c> 太久 | **自癒**：刪除，讓同一把 key 的重送可以重做（理由見 <see cref="IIdempotencyStore.RemoveStaleInProgress"/>） |
/// | Pending 退款／撥款太久 | **只告警**。設計卡寫的「主動查 PSP／銀行再補記或回滾」目前做不到——這系統沒有退款與撥款的外部查詢介面
///   （<c>IPspSettlementReportClient</c> 只能查收單交易），要有真實 PSP／銀行合約才能接；先把「卡住了」這個事實浮出來 |
/// | Outbox 一直送不出去 | **看整體指標，不對單筆告警**：最老待送事件存活時間、重送中筆數、死信深度與涉及的商家數；
///   商家端點壞掉是共同原因，會同時卡一大片，逐筆告警一次 5000 封只會淹沒維運 |
/// | 人工覆核佇列沒人看 | **催人**：依存放時間逐級升級（超過 24 小時 Error、超過 72 小時 Critical）。目前只有日誌，沒有通知通道 |
///
/// 門檻（冪等 10 分鐘、Pending 30 分鐘）是**假設值**，不是量過的處理時間。
/// </summary>
public class ScanStuckStatesHandler(
    IIdempotencyStore idempotencyStore,
    IStuckStateQueries queries,
    IOutboxRepository outbox,
    IClock clock,
    ILogger<ScanStuckStatesHandler> logger) : IRequestHandler<ScanStuckStatesCommand, ScanStuckStatesResult>
{
    public TimeSpan IdempotencyInProgressTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan PendingThreshold { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>最老待送事件存活超過這麼久，代表搬運已經沒有在消化（假設值）。</summary>
    public TimeSpan OutboxOldestPendingThreshold { get; init; } = TimeSpan.FromMinutes(15);

    public async Task<ScanStuckStatesResult> Handle(ScanStuckStatesCommand request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;

        int removed = idempotencyStore.RemoveStaleInProgress(now - IdempotencyInProgressTimeout);
        if (removed > 0)
        {
            logger.LogWarning("冪等紀錄 {Count} 筆處理中超過 {Minutes} 分鐘，視為請求已死，已刪除讓重送可重做",
                removed, IdempotencyInProgressTimeout.TotalMinutes);
        }

        StuckStateCounts counts = await queries.CountAsync(now, PendingThreshold);
        OutboxStats outboxStats = await outbox.GetStatsAsync(now);

        if (outboxStats.OldestPendingAgeSeconds > OutboxOldestPendingThreshold.TotalSeconds)
        {
            logger.LogError("Outbox 最老一筆待送事件已存活 {Seconds} 秒（重送中 {Retrying} 筆／待送共 {Pending} 筆）——商家端點可能壞了，或搬運程序沒在消化",
                outboxStats.OldestPendingAgeSeconds, outboxStats.RetryingTotal, outboxStats.PendingTotal);
        }

        if (outboxStats.DeadTotal > 0)
        {
            // 彙總成一行：死信是「要有人處理」的存量，不是每筆各發一次的事件。
            logger.LogError("Outbox 死信共 {Dead} 筆，涉及 {Merchants} 家商家——維運可重放，商家也可用拉取介面補撈",
                outboxStats.DeadTotal, outboxStats.DeadMerchants);
        }

        if (counts.PendingRefundsStuck > 0)
        {
            logger.LogError("有 {Count} 筆退款 Pending 超過 {Minutes} 分鐘（共 {Total} 筆 Pending）——沒有外部查詢介面可自動確認，需人工查證",
                counts.PendingRefundsStuck, PendingThreshold.TotalMinutes, counts.PendingRefundsTotal);
        }

        if (counts.PendingPayoutsStuck > 0)
        {
            logger.LogError("有 {Count} 筆撥款 Pending 超過 {Minutes} 分鐘（共 {Total} 筆 Pending）——沒有銀行查詢介面可自動確認，需人工查證",
                counts.PendingPayoutsStuck, PendingThreshold.TotalMinutes, counts.PendingPayoutsTotal);
        }

        if (counts.OpenDiscrepanciesOver72Hours > 0)
        {
            logger.LogCritical("人工覆核佇列有 {Count} 筆超過 72 小時沒人處理（共 {Total} 筆未處理）",
                counts.OpenDiscrepanciesOver72Hours, counts.OpenDiscrepanciesTotal);
        }
        else if (counts.OpenDiscrepanciesOver24Hours > 0)
        {
            logger.LogError("人工覆核佇列有 {Count} 筆超過 24 小時沒人處理（共 {Total} 筆未處理）",
                counts.OpenDiscrepanciesOver24Hours, counts.OpenDiscrepanciesTotal);
        }

        return new ScanStuckStatesResult(removed, counts, outboxStats);
    }
}
