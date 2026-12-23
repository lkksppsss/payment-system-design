using MediatR;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Operations;

namespace PaymentSystem.Api.Features.Queries.GetJobHealth;

/// <summary>
/// 各排程 job 的心跳健康度（design/08-stuck-detection-and-outbox-giveup.md §5）。
/// **告警條件是訊號缺席**：<c>now − 最後成功時間 &gt; 2 × 排程間隔</c>。外部監控（探針、Prometheus 黑盒探測等）
/// 以這個端點的狀態碼為準：任何一支過期就回 503。
/// </summary>
public record GetJobHealthQuery : IRequest<JobHealthReport>;

public record JobHealthItem(
    string JobName,
    DateTimeOffset LastSuccessAt,
    int ExpectedIntervalSeconds,
    bool Stale,
    int LastScanned,
    int LastFound,
    int LastHandled,
    int ConsecutiveQuietRuns);

public record JobHealthReport(bool Healthy, IReadOnlyList<JobHealthItem> Jobs);

public class GetJobHealthHandler(IJobHeartbeatRepository heartbeats, IClock clock) : IRequestHandler<GetJobHealthQuery, JobHealthReport>
{
    public async Task<JobHealthReport> Handle(GetJobHealthQuery request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        IReadOnlyList<JobHeartbeat> all = await heartbeats.GetAllAsync();

        List<JobHealthItem> items = all
            .Select(h => new JobHealthItem(
                h.JobName, h.LastSuccessAt, h.ExpectedIntervalSeconds, h.IsStale(now),
                h.LastScanned, h.LastFound, h.LastHandled, h.ConsecutiveQuietRuns))
            .ToList();

        return new JobHealthReport(items.All(i => !i.Stale), items);
    }
}
