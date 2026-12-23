using System.Collections.Concurrent;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Infrastructure.Reconciliation;

/// <summary>
/// 存放測試用的自訂報表（見 <see cref="StubPspSettlementReportClient"/>）。獨立成 Singleton，
/// 讓「seed 一份自訂報表」與「跑批次」這兩個各自獨立的 HTTP 請求／排程觸發能共享同一份狀態
/// ——這系統沒有真實 PSP 可打，端到端驗證要靠手動塞資料模擬三種差異（design/06-reconciliation.md）。
/// </summary>
public class ReconciliationReportOverrideStore
{
    private readonly ConcurrentDictionary<DateOnly, PspSettlementReport> _overrides = new();

    public void Set(DateOnly date, PspSettlementReport report) => _overrides[date] = report;

    public void Clear(DateOnly date) => _overrides.TryRemove(date, out _);

    public bool TryGet(DateOnly date, out PspSettlementReport report) => _overrides.TryGetValue(date, out report!);
}

/// <summary>
/// <see cref="IPspSettlementReportClient"/> 的佔位實作。這系統從起就把 PSP 當外部黑盒——
/// 只決定契約、不碰內部，這裡同樣不真的打任何外部 API。
///
/// **預設行為＝把我方這個時間窗內的 Captured 付款原樣回聲**（等於「PSP 完全同意我方紀錄」），
/// 讓對帳批次在沒有真實 PSP 整合的情況下也能跑通、驗證主流程不會炸；要驗證三種差異的實際處理路徑，
/// 用 <see cref="ReconciliationReportOverrideStore"/> 塞一份自訂報表（見 ReconciliationController
/// 的測試用端點）。
///
/// <see cref="QueryTransactionAsync"/> **固定回傳 null**（查無此筆）——沒有真實 PSP 可問，
/// 誠實回報「問不到」比假裝查到更好；這代表本版本的 LocalOnly 差異一律會被寫進覆核佇列，
/// 主動查詢＋確認那道降噪機制的效果要等真的接上 PSP 才會顯現，這是已知的佔位限制。
/// </summary>
public class StubPspSettlementReportClient(
    IPaymentRepository paymentRepository,
    ReconciliationReportOverrideStore overrides) : IPspSettlementReportClient
{
    public async Task<PspSettlementReport> FetchDailyReportAsync(DateOnly reportDate, CancellationToken cancellationToken)
    {
        if (overrides.TryGet(reportDate, out var overridden))
        {
            return overridden;
        }

        var from = new DateTimeOffset(reportDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var to = from.AddDays(1);

        // 回聲報表要涵蓋全部分桶（2026-10-21 起 repository 只能按桶查詢）；只是佔位實作，逐桶撈再合併即可。
        var lines = new List<PspSettlementLine>();
        for (int bucketNo = 0; bucketNo < ReconciliationBuckets.Count; bucketNo++)
        {
            IReadOnlyList<Payment> captured = await paymentRepository.GetCapturedBetweenAsync(from, to, bucketNo);
            lines.AddRange(captured.Select(p => new PspSettlementLine(p.PspTransactionId, p.AmountMinorUnit, p.Currency)));
        }

        long total = lines.Sum(l => l.AmountMinorUnit);
        string currency = lines.Count > 0 ? lines[0].Currency : "TWD";

        return new PspSettlementReport(lines.Count, total, currency, lines);
    }

    public Task<PspTransactionQueryResult?> QueryTransactionAsync(string pspTransactionId, CancellationToken cancellationToken) =>
        Task.FromResult<PspTransactionQueryResult?>(null);
}
