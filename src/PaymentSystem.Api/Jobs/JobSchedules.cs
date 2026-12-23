namespace PaymentSystem.Api.Jobs;

/// <summary>
/// 所有排程 job 的名稱、cron、預期間隔——**單一來源**：Quartz 註冊與心跳健康檢查共用，
/// 否則改了排程卻忘了改告警門檻，心跳會永遠誤報或永遠漏報。
/// 時間點是**假設值**，不是量過的（理由見各 job；真實 PSP／規模資料出現後回頭校正，可逆成本低）。
/// </summary>
public static class JobSchedules
{
    public sealed record Schedule(string Name, string Cron, int IntervalSeconds);

    /// <summary>每日 08:00，假設 PSP 報表台灣時間上午已就緒（design/06-reconciliation.md）。</summary>
    public static readonly Schedule Reconciliation = new(nameof(ReconciliationJob), "0 0 8 * * ?", 86400);

    /// <summary>每日 09:00，排在對帳之後只為避免同時搶資源，沒有先後依賴。</summary>
    public static readonly Schedule AuthorizationExpiry = new(nameof(AuthorizationExpiryJob), "0 0 9 * * ?", 86400);

    /// <summary>每 15 分鐘（假設值）：頻率決定了「帳不對」最久多久才被發現。</summary>
    public static readonly Schedule ConservationCheck = new(nameof(ConservationCheckJob), "0 0/15 * * * ?", 900);

    /// <summary>每 15 分鐘，錯開守恆檢查 5 分鐘避免同時掃表（假設值）。</summary>
    public static readonly Schedule StuckScan = new(nameof(StuckScanJob), "0 5/15 * * * ?", 900);

    /// <summary>每 30 秒搬運一批到時間的 Outbox 事件。心跳預期間隔 30 秒，所以 60 秒沒成功就算過期。</summary>
    public static readonly Schedule OutboxRelay = new(nameof(OutboxRelayJob), "0/30 * * * * ?", 30);

    /// <summary>每分鐘把 PSP 結果暫存區補寫回資料庫（假設值）。</summary>
    public static readonly Schedule PspSpoolDrain = new(nameof(PspSpoolDrainJob), "0 * * * * ?", 60);

    public static readonly IReadOnlyList<Schedule> All = [Reconciliation, AuthorizationExpiry, ConservationCheck, StuckScan, OutboxRelay, PspSpoolDrain];
}
