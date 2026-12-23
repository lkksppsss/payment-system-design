using PaymentSystem.Api.Jobs;
using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Api.Operations;

/// <summary>
/// 啟動時為每支排程 job 補一列心跳（以現在當作第一次成功）。沒有這一步的話，部署後到第一次排程之前
/// （每日 job 最久一整天）心跳表是空的：要嘛永遠不報、要嘛一開始就誤報，兩者都不對。
/// 補不補得到都不該擋住應用程式啟動（資料庫暫時連不上時，這裡只記一筆警告）。
/// </summary>
public class JobHeartbeatSeeder(IServiceScopeFactory scopeFactory, IClock clock, ILogger<JobHeartbeatSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using IServiceScope scope = scopeFactory.CreateScope();
            var heartbeats = scope.ServiceProvider.GetRequiredService<IJobHeartbeatRepository>();

            foreach (JobSchedules.Schedule schedule in JobSchedules.All)
            {
                await heartbeats.EnsureSeededAsync(schedule.Name, schedule.IntervalSeconds, clock.UtcNow);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "補排程心跳起始列失敗，不影響啟動；第一次 job 成功後心跳會自行建立");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
