using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Operations;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// 守恆檢查的查詢（design/08-conservation-checks.md）。**讀取走主庫、當下加總**——這是檢查「整個系統加總後」
/// 是否成立，不是單筆交易的借貸平衡（那個由 <c>LedgerTransaction.Create</c> 在型別上擋住）。
/// </summary>
public interface IConservationQueries
{
    Task<ConservationReport> RunAsync();
}

public interface IJobHeartbeatRepository
{
    /// <summary>為還沒有紀錄的 job 補一列（以現在當作第一次成功，避免部署後誤報過期）。</summary>
    Task EnsureSeededAsync(string jobName, int expectedIntervalSeconds, DateTimeOffset now);

    /// <summary>一輪成功跑完之後記錄（心跳＋每輪輸出）。不存在時當場補建。</summary>
    Task RecordSuccessAsync(string jobName, int expectedIntervalSeconds, DateTimeOffset now, int scanned, int found, int handled);

    Task<IReadOnlyList<JobHeartbeat>> GetAllAsync();
}

/// <summary>全域撥款開關的稽核寫入（開關本身存在 DB 之外，不是追蹤中的實體，見 <see cref="PayoutGateHistory"/>）。</summary>
public interface IPayoutGateHistoryRepository
{
    void Add(PayoutGateHistory history);
}

/// <summary>讀帳務交易表目前的 IDENTITY 值，用來偵測「資料庫被還原成較舊的狀態」。</summary>
public interface IIdentityHighWaterReader
{
    Task<long> GetLedgerTransactionIdentityAsync();
}

/// <summary>
/// 全域撥款開關（design/08-launch-fear-list.md §7）：**存在 DB 之外**——DB 還原會讓 DB 內的旗標回到備份當下的值
/// （通常是「開」），開關若放在 DB 裡，還原後等於悄悄重新開放。
/// </summary>
public interface IPayoutGate
{
    bool IsOpen { get; }

    /// <summary>目前狀態的簡述（日誌／回應用），例如關閉原因。</summary>
    string Description { get; }

    void Open(string reason);

    void Close(string reason);
}

/// <summary>卡住狀態的計數查詢（唯讀，不改任何資料）。</summary>
public interface IStuckStateQueries
{
    Task<StuckStateCounts> CountAsync(DateTimeOffset now, TimeSpan pendingThreshold);
}

/// <summary>Outbox 的 repository（design/08-stuck-detection-and-outbox-giveup.md）。</summary>
public interface IOutboxRepository
{
    void Add(PaymentSystem.Domain.Outbox.OutboxMessage message);

    /// <summary>撤銷一筆還沒真的提交的 Add（並發重試時，跟其他 repository 的 Discard 同一個理由）。</summary>
    void Discard(PaymentSystem.Domain.Outbox.OutboxMessage message);

    /// <summary>到了重送時間的待送事件，依下次嘗試時間排序，最多 <paramref name="take"/> 筆。</summary>
    Task<IReadOnlyList<PaymentSystem.Domain.Outbox.OutboxMessage>> GetDueAsync(DateTimeOffset now, int take);

    Task<PaymentSystem.Domain.Outbox.OutboxMessage?> GetByEventIdAsync(Guid eventId);

    /// <summary>某商家「這個 Id 之後」的所有事件（不分狀態），依 Id 遞增——商家拉取介面的游標分頁。</summary>
    Task<IReadOnlyList<PaymentSystem.Domain.Outbox.OutboxMessage>> GetForMerchantAfterAsync(long merchantId, long afterId, int take);

    /// <summary>某商家目前的死信。</summary>
    Task<IReadOnlyList<PaymentSystem.Domain.Outbox.OutboxMessage>> GetDeadForMerchantAsync(long merchantId);

    Task<PaymentSystem.Domain.Outbox.OutboxStats> GetStatsAsync(DateTimeOffset now);

    Task ReloadAsync(PaymentSystem.Domain.Outbox.OutboxMessage message);
}

/// <summary>搬運事件給商家的用戶端。沒有真實商家端點可接，目前是佔位版（見 StubMerchantWebhookClient）。</summary>
public interface IMerchantWebhookClient
{
    Task<PaymentSystem.Domain.Outbox.WebhookDeliveryResult> SendAsync(PaymentSystem.Domain.Outbox.OutboxMessage message, CancellationToken cancellationToken);
}
