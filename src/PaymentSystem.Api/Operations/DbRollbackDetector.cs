using System.Text.Json;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

namespace PaymentSystem.Api.Operations;

/// <summary>
/// 偵測「資料庫被還原成較舊的狀態」，並**自動關閉全域撥款**（design/08-launch-fear-list.md §7：還原後撥款預設關閉，
/// 對齊銀行對帳單後才由維運明確開啟）。
///
/// 做法：定期把帳務交易表的 IDENTITY 值記到**檔案**（DB 之外）；IDENTITY 只增不減（DELETE 也不會讓它倒退），
/// 所以哪天讀到的值比檔案記錄的小，就代表資料庫回到了過去——只有還原備份才會這樣。
/// 偵測到就關閉撥款並寫稽核（ActorType＝Job）、LogCritical，之後把記錄更新成現在的值，避免每輪重複告警。
///
/// 限制（誠實說）：
/// - 偵測延遲最長一個檢查週期（預設 5 分鐘）；這段時間內撥款仍可能進行。
/// - 檔案是單機的；多實例部署時要改共用儲存。
/// - 只靠一個資料表的 IDENTITY，不是完整的還原偵測；但「還原備份讓 IDENTITY 倒退」在這個設計裡是可靠的訊號。
/// </summary>
public class DbRollbackDetector(
    IServiceScopeFactory scopeFactory,
    IPayoutGate gate,
    IConfiguration configuration,
    ILogger<DbRollbackDetector> logger) : BackgroundService
{
    private sealed record HighWaterMark(long LedgerTransactionIdentity, DateTimeOffset RecordedAt);

    private readonly string _path = configuration["Payouts:HighWaterMarkPath"]
                                    ?? Path.Combine(AppContext.BaseDirectory, "data", "ledger-high-water.json");

    private readonly TimeSpan _interval = TimeSpan.FromSeconds(configuration.GetValue("Payouts:RollbackCheckSeconds", 300));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 稍等一下再開始，讓應用程式與資料庫連線先就緒。
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 偵測本身出錯（例如資料庫暫時連不上）不能讓整個程序倒掉，下一輪再試。
                logger.LogWarning(ex, "還原偵測本輪失敗，下一輪重試");
            }

            await Task.Delay(_interval, stoppingToken);
        }
    }

    public async Task CheckOnceAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IIdentityHighWaterReader>();

        long current = await reader.GetLedgerTransactionIdentityAsync();
        HighWaterMark? recorded = Read();

        if (recorded is not null && current < recorded.LedgerTransactionIdentity)
        {
            string reason = $"偵測到資料庫疑似被還原到較舊的狀態：帳務交易 IDENTITY 現在 {current}，先前記錄過 {recorded.LedgerTransactionIdentity}"
                            + $"（{recorded.RecordedAt:u}）。撥款已自動關閉，需對齊銀行對帳單後由維運明確開啟";

            logger.LogCritical("{Reason}", reason);

            if (gate.IsOpen)
            {
                var actorContext = scope.ServiceProvider.GetRequiredService<IActorContext>();
                actorContext.Set(Actor.Job(nameof(DbRollbackDetector)));

                // 先寫稽核、再翻開關（理由見 SetPayoutGateHandler）。
                scope.ServiceProvider.GetRequiredService<IPayoutGateHistoryRepository>().Add(new PayoutGateHistory(
                    PayoutGateHistory.OpenState, PayoutGateHistory.ClosedState, actorContext.Current,
                    AuditReasonCode.PayoutGateClosed, reason, actorContext.CorrelationId, DateTimeOffset.UtcNow));
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

                gate.Close(reason);
            }
        }

        // 記錄只升不降，正常情況下跟著 IDENTITY 往前；偵測到倒退後也更新成現在的值，避免每輪重複觸發。
        if (recorded is null || current != recorded.LedgerTransactionIdentity)
        {
            Write(new HighWaterMark(current, DateTimeOffset.UtcNow));
        }
    }

    private HighWaterMark? Read()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<HighWaterMark>(File.ReadAllText(_path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "還原偵測記錄檔 {Path} 讀不出來，這一輪當作沒有記錄", _path);
            return null;
        }
    }

    private void Write(HighWaterMark mark)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(mark));
        File.Move(temp, _path, overwrite: true);
    }
}
