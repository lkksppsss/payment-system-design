using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Features.Commands.RunReconciliation;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

using Quartz;

namespace PaymentSystem.Api.Jobs;

/// <summary>
/// 對帳批次的排程觸發（design/06-reconciliation.md）。**薄——只負責「該跑了、跑昨天」，
/// 實際邏輯全在 RunReconciliationHandler**，跟其他 use case 的 Controller 只做 HTTP In/Out 同一個分工。
///
/// 2026-09-17 決策翻案：原定用 Python 拆獨立元件、體驗跨進程代價；改用 Quartz.NET 排程 job，
/// 保留「非即時、獨立於 capture/refund 那些 handler 呼叫路徑」的設計精神，不換語言

/// </summary>
public class ReconciliationJob(
    IMediator mediator,
    IActorContext actorContext,
    IJobHeartbeatRepository heartbeats,
    IClock clock,
    ILogger<ReconciliationJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        actorContext.Set(Actor.Job(nameof(ReconciliationJob)));
        actorContext.CorrelationId = Guid.NewGuid().ToString("N");

        // 抓昨天（T+1）——今天跑，PSP 報表對應的是昨天一整天的結算。
        DateOnly batchDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

        RunReconciliationResult result = await mediator.Send(
            new RunReconciliationCommand(batchDate), cancellationToken);

        if (!result.Success)
        {
            // 完整性檢查失敗已經在 Handler 內用 LogCritical 記過一次——這裡不重複記，
            // 只補一句排程層級的事實：這次排程沒有產出任何比對結果。
            logger.LogError("對帳批次 {BatchDate} 未完成（{Reason}），本次排程沒有任何比對結果", batchDate, result.FailureReason);
            return;
        }

        logger.LogInformation(
            "對帳批次 {BatchDate} 完成：相符 {Matched}／你有對方沒有 {LocalOnly}／對方有你沒有 {RemoteOnly}／金額不同 {AmountMismatch}",
            batchDate, result.MatchedCount, result.LocalOnlyCount, result.RemoteOnlyCount, result.AmountMismatchCount);

        // 心跳＋每輪輸出：只有整輪完成才更新；完整性檢查失敗、沒有比對結果的那一輪不算成功，過期後會被心跳抓到。
        int discrepancies = result.LocalOnlyCount + result.RemoteOnlyCount + result.AmountMismatchCount;
        await heartbeats.RecordSuccessAsync(
            JobSchedules.Reconciliation.Name, JobSchedules.Reconciliation.IntervalSeconds, clock.UtcNow,
            scanned: result.MatchedCount + discrepancies, found: discrepancies, handled: discrepancies);
    }
}
