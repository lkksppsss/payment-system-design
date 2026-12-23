using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Features.Commands.DrainPspSpool;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

using Quartz;

namespace PaymentSystem.Api.Jobs;

/// <summary>PSP 結果暫存區補寫的排程觸發。**薄**——邏輯在 <see cref="DrainPspSpoolHandler"/>。</summary>
[DisallowConcurrentExecution]
public class PspSpoolDrainJob(
    IMediator mediator,
    IActorContext actorContext,
    IJobHeartbeatRepository heartbeats,
    IClock clock,
    ILogger<PspSpoolDrainJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        actorContext.Set(Actor.Job(nameof(PspSpoolDrainJob)));
        actorContext.CorrelationId = Guid.NewGuid().ToString("N");

        DrainPspSpoolResult result = await mediator.Send(new DrainPspSpoolCommand(), cancellationToken);

        if (result.Total > 0)
        {
            logger.LogWarning(
                "PSP 結果暫存區有 {Total} 筆（最老存活 {Age} 秒）：補寫 {Recovered}／資料庫已有 {Already}／本輪略過 {Skipped}／需人工 {Stuck}",
                result.Total, result.OldestAgeSeconds, result.Recovered, result.AlreadyRecorded, result.Skipped, result.Stuck);
        }

        // 暫存區平常是空的，scanned 常為 0 是正常的；有東西就代表曾經有授權沒寫進資料庫，found＝需要補寫的筆數。
        await heartbeats.RecordSuccessAsync(
            JobSchedules.PspSpoolDrain.Name, JobSchedules.PspSpoolDrain.IntervalSeconds, clock.UtcNow,
            scanned: result.Total, found: result.Total, handled: result.Recovered + result.AlreadyRecorded);
    }
}
