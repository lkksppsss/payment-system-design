using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Features.Commands.RunConservationCheck;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

using Quartz;

namespace PaymentSystem.Api.Jobs;

/// <summary>守恆檢查的排程觸發。**薄**——只負責「該跑了」與收尾的心跳，邏輯全在 <see cref="RunConservationCheckHandler"/>。</summary>
public class ConservationCheckJob(
    IMediator mediator,
    IActorContext actorContext,
    IJobHeartbeatRepository heartbeats,
    IClock clock,
    ILogger<ConservationCheckJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        actorContext.Set(Actor.Job(nameof(ConservationCheckJob)));
        actorContext.CorrelationId = Guid.NewGuid().ToString("N");

        RunConservationCheckResult result = await mediator.Send(new RunConservationCheckCommand(), cancellationToken);

        logger.LogInformation(
            "守恆檢查完成：檢查 {Checked} 項／確認不成立 {Confirmed} 條／新關閉商家撥款 {Blocked} 家／斷路器 {CircuitBroken}／無法歸屬 {Unattributed} 條",
            result.ItemsChecked, result.ConfirmedFindings, result.MerchantsBlocked, result.CircuitBroken, result.UnattributedFindings);

        // 心跳＋每輪輸出：只在整輪成功跑完才更新，沒跑或中途丟例外就不更新，過期自然浮現。
        await heartbeats.RecordSuccessAsync(
            JobSchedules.ConservationCheck.Name, JobSchedules.ConservationCheck.IntervalSeconds, clock.UtcNow,
            scanned: result.ItemsChecked, found: result.ConfirmedFindings, handled: result.MerchantsBlocked);
    }
}
