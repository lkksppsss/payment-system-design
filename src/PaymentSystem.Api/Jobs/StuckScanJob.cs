using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Features.Commands.ScanStuckStates;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

using Quartz;

namespace PaymentSystem.Api.Jobs;

/// <summary>卡住狀態掃描的排程觸發。**薄**——邏輯在 <see cref="ScanStuckStatesHandler"/>。</summary>
public class StuckScanJob(
    IMediator mediator,
    IActorContext actorContext,
    IJobHeartbeatRepository heartbeats,
    IClock clock,
    ILogger<StuckScanJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        actorContext.Set(Actor.Job(nameof(StuckScanJob)));
        actorContext.CorrelationId = Guid.NewGuid().ToString("N");

        ScanStuckStatesResult result = await mediator.Send(new ScanStuckStatesCommand(), cancellationToken);

        logger.LogInformation("卡住狀態掃描完成：檢視 {Scanned} 筆／卡住 {Found} 筆／自癒 {Healed} 筆", result.Scanned, result.Found, result.StaleIdempotencyRemoved);

        await heartbeats.RecordSuccessAsync(
            JobSchedules.StuckScan.Name, JobSchedules.StuckScan.IntervalSeconds, clock.UtcNow,
            scanned: result.Scanned, found: result.Found, handled: result.StaleIdempotencyRemoved);
    }
}
