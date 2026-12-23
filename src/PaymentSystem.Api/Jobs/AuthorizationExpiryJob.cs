using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Features.Commands.ExpireAuthorizations;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

using Quartz;

namespace PaymentSystem.Api.Jobs;

/// <summary>
/// 過期授權自動釋放的排程觸發（2026-09-18，design/01-funds-flow.md 提過的規則第一次落地）。
/// **薄**——只負責「該跑了」，實際邏輯全在 ExpireAuthorizationsHandler，跟 ReconciliationJob 同一個分工。
/// </summary>
public class AuthorizationExpiryJob(
    IMediator mediator,
    IActorContext actorContext,
    IJobHeartbeatRepository heartbeats,
    IClock clock,
    ILogger<AuthorizationExpiryJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        actorContext.Set(Actor.Job(nameof(AuthorizationExpiryJob)));
        actorContext.CorrelationId = Guid.NewGuid().ToString("N");

        ExpireAuthorizationsResult result = await mediator.Send(new ExpireAuthorizationsCommand(), cancellationToken);

        logger.LogInformation(
            "過期授權釋放排程完成：Voided {VoidedCount} 筆／跳過（狀態已被改走或衝突超限）{SkippedCount} 筆",
            result.VoidedCount, result.SkippedCount);

        // 心跳＋每輪輸出（design/08-stuck-detection-and-outbox-giveup.md §5）：整輪成功才更新。
        await heartbeats.RecordSuccessAsync(
            JobSchedules.AuthorizationExpiry.Name, JobSchedules.AuthorizationExpiry.IntervalSeconds, clock.UtcNow,
            scanned: result.VoidedCount + result.SkippedCount, found: result.VoidedCount + result.SkippedCount, handled: result.VoidedCount);
    }
}
