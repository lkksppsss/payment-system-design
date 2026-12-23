using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Features.Commands.DeliverOutbox;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

using Quartz;

namespace PaymentSystem.Api.Jobs;

/// <summary>
/// Outbox 搬運的排程觸發。**薄**——邏輯在 <see cref="DeliverOutboxHandler"/>。
/// <c>DisallowConcurrentExecution</c> 只防「同一個實例上前一輪還沒跑完下一輪又開始」；多實例同時跑由
/// <c>OutboxMessage.RowVersion</c> 兜底（輸家略過）。
/// </summary>
[DisallowConcurrentExecution]
public class OutboxRelayJob(
    IMediator mediator,
    IActorContext actorContext,
    IJobHeartbeatRepository heartbeats,
    IClock clock,
    ILogger<OutboxRelayJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        actorContext.Set(Actor.Job(nameof(OutboxRelayJob)));
        actorContext.CorrelationId = Guid.NewGuid().ToString("N");

        DeliverOutboxResult result = await mediator.Send(new DeliverOutboxCommand(), cancellationToken);

        if (result.Due > 0)
        {
            logger.LogInformation("Outbox 搬運完成：到時間 {Due} 筆／送達 {Delivered}／待重送 {Retrying}／新進死信 {Dead}／略過 {Skipped}",
                result.Due, result.Delivered, result.Retrying, result.Dead, result.Skipped);
        }

        // 心跳＋每輪輸出。Outbox 空閒時 scanned 常為 0 是正常的，所以這支 job 的「連續為 0」不構成告警，
        // 只看心跳有沒有過期；真正的整體健康看 Outbox 指標（最老待送事件存活時間、死信深度）。
        await heartbeats.RecordSuccessAsync(
            JobSchedules.OutboxRelay.Name, JobSchedules.OutboxRelay.IntervalSeconds, clock.UtcNow,
            scanned: result.Due, found: result.Retrying + result.Dead, handled: result.Delivered);
    }
}
