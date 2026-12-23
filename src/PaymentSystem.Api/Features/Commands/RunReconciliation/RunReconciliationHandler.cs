using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Api.Features.Commands.RunReconciliation;

/// <summary>
/// 對帳批次主邏輯（design/06-reconciliation.md）。**不是即時路徑的一部分**——
/// 由 <c>PaymentSystem.Api/Jobs/ReconciliationJob.cs</c> 排程觸發，或走
/// <c>ReconciliationController</c> 的測試用端點手動觸發，跟 capture/refund 那些 use case 不共用呼叫路徑。
/// 2026-10-21（design/07-reconciliation-scale.md）：×100 量級下改成**hash 分桶**——
/// 依 <c>hash(PspTransactionId) % 64</c> 一桶一桶處理，每桶一筆進度紀錄（<see cref="ReconciliationBucketRun"/>）、
/// 可獨立重跑。同一筆交易在我方與報表兩邊必落同一桶，所以**單桶內兩個方向（我方有／報表有）都能獨立判斷**，
/// 不需要等其他桶完成後的收尾步驟。
/// </summary>
public class RunReconciliationHandler(
    IPaymentRepository paymentRepository,
    IReconciliationRepository reconciliationRepository,
    IPspSettlementReportClient pspClient,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<RunReconciliationHandler> logger) : IRequestHandler<RunReconciliationCommand, RunReconciliationResult>
{
    /// <summary>已認領但沒做完的桶，超過這段時間視為 worker 已掛，可被重新認領。</summary>
    public TimeSpan ClaimTimeout { get; init; } = TimeSpan.FromMinutes(30);

    public async Task<RunReconciliationResult> Handle(RunReconciliationCommand request, CancellationToken cancellationToken)
    {
        PspSettlementReport report = await pspClient.FetchDailyReportAsync(request.BatchDate, cancellationToken);

        // 完整性檢查先行——報表本身殘缺（如分頁 API 只抓到一半）逐筆比對前就要攔下，
        // 否則系統性事故會偽裝成一批正常的 LocalOnly 時間差，被下面的降噪機制悶掉。見失敗模式表。
        long actualTotal = report.Lines.Sum(l => l.AmountMinorUnit);
        if (report.Lines.Count != report.DeclaredLineCount || actualTotal != report.DeclaredTotalAmountMinorUnit)
        {
            logger.LogCritical(
                "對帳批次 {BatchDate} 中止：報表完整性檢查失敗（宣告 {DeclaredCount} 筆／{DeclaredTotal}，實際抓到 {ActualCount} 筆／{ActualTotal}）——懷疑報表本身殘缺，不逐筆比對，需人工確認 PSP 報表來源",
                request.BatchDate, report.DeclaredLineCount, report.DeclaredTotalAmountMinorUnit, report.Lines.Count, actualTotal);
            return new RunReconciliationResult(false, "ReportIncomplete", 0, 0, 0, 0);
        }

        var fromInclusive = new DateTimeOffset(request.BatchDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toExclusive = fromInclusive.AddDays(1);

        // 報表行依分桶分組。（目前 stub 一次回傳整份報表；真實 PSP 若提供串流或分頁，這裡可改成按桶讀取。）
        Dictionary<int, List<PspSettlementLine>> linesByBucket = report.Lines
            .GroupBy(l => ReconciliationBuckets.For(l.PspTransactionId))
            .ToDictionary(g => g.Key, g => g.ToList());

        int matched = 0, localOnly = 0, remoteOnly = 0, amountMismatch = 0;
        int bucketsProcessed = 0, bucketsSkipped = 0;

        for (int bucketNo = 0; bucketNo < ReconciliationBuckets.Count; bucketNo++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ReconciliationBucketRun? run = await TryClaimAsync(request.BatchDate, bucketNo);
            if (run is null)
            {
                bucketsSkipped++; // 已完成，或別的 worker 仍在處理
                continue;
            }

            IReadOnlyList<Payment> ourCaptures = await paymentRepository.GetCapturedBetweenAsync(fromInclusive, toExclusive, bucketNo);
            List<PspSettlementLine> lines = linesByBucket.GetValueOrDefault(bucketNo) ?? [];

            BucketCounts counts = await ProcessBucketAsync(request.BatchDate, ourCaptures, lines, cancellationToken);
            matched += counts.Matched;
            localOnly += counts.LocalOnly;
            remoteOnly += counts.RemoteOnly;
            amountMismatch += counts.AmountMismatch;

            run.MarkDone(clock.UtcNow);
            await unitOfWork.SaveChangesAsync();
            bucketsProcessed++;
        }

        return new RunReconciliationResult(true, null, matched, localOnly, remoteOnly, amountMismatch, bucketsProcessed, bucketsSkipped);
    }

    /// <summary>
    /// 認領一桶：沒有進度紀錄就插入（複合主鍵衝突＝別的 worker 先認領了）；已有但是已認領逾時的可重新認領；
    /// 已完成或仍在時限內的不處理。成功回傳進度物件，失敗回傳 null。
    /// </summary>
    private async Task<ReconciliationBucketRun?> TryClaimAsync(DateOnly batchDate, int bucketNo)
    {
        ReconciliationBucketRun? run = await reconciliationRepository.GetBucketRunAsync(batchDate, bucketNo);

        if (run is null)
        {
            run = ReconciliationBucketRun.Claim(batchDate, bucketNo, clock.UtcNow);
            reconciliationRepository.AddBucketRun(run);

            try
            {
                await unitOfWork.SaveChangesAsync();
                return run;
            }
            catch (DbUpdateException)
            {
                reconciliationRepository.DiscardBucketRun(run);
                return null;
            }
        }

        if (!run.TryReclaim(clock.UtcNow, ClaimTimeout))
        {
            return null;
        }

        try
        {
            await unitOfWork.SaveChangesAsync();
            return run;
        }
        catch (DbUpdateConcurrencyException)
        {
            await reconciliationRepository.ReloadBucketRunAsync(run);
            return null;
        }
    }

    private async Task<BucketCounts> ProcessBucketAsync(
        DateOnly batchDate,
        IReadOnlyList<Payment> ourCaptures,
        List<PspSettlementLine> lines,
        CancellationToken cancellationToken)
    {
        Dictionary<string, PspSettlementLine> reportByTxnId = lines.ToDictionary(l => l.PspTransactionId);
        var matchedTxnIds = new HashSet<string>();

        int matched = 0, localOnly = 0, remoteOnly = 0, amountMismatch = 0;

        foreach (Payment payment in ourCaptures)
        {
            if (!reportByTxnId.TryGetValue(payment.PspTransactionId, out PspSettlementLine? line))
            {
                // 你有，對方沒有——先主動查詢確認，不是報表單純還沒到齊就直接判異常。
                PspTransactionQueryResult? queried = await pspClient.QueryTransactionAsync(payment.PspTransactionId, cancellationToken);
                if (queried is { Captured: true })
                {
                    // PSP 那邊其實有，只是這份報表還沒到齊——正常時間差，下一批次再看，不寫進覆核佇列。
                    continue;
                }

                if (await RecordAsync(
                    ReconciliationDiscrepancy.LocalOnly(payment.Id, payment.PspTransactionId, payment.Amount, batchDate, clock.UtcNow),
                    cancellationToken))
                {
                    localOnly++;
                }
                continue;
            }

            matchedTxnIds.Add(payment.PspTransactionId);

            if (line.AmountMinorUnit != payment.AmountMinorUnit || line.Currency != payment.Currency)
            {
                if (await RecordAsync(
                    ReconciliationDiscrepancy.AmountMismatch(
                        payment.Id, payment.PspTransactionId, payment.Amount, new Money(line.AmountMinorUnit, line.Currency), batchDate, clock.UtcNow),
                    cancellationToken))
                {
                    amountMismatch++;
                }
                continue;
            }

            matched++;
        }

        foreach (PspSettlementLine line in lines)
        {
            if (matchedTxnIds.Contains(line.PspTransactionId))
            {
                continue;
            }

            // 對方有，我方這個時間窗內找不到對應的 Captured 付款——不主動查詢緩衝，直接進人工覆核
            // （不像 LocalOnly 有「報表延遲」這個良性解釋，這一類本來就沒有先降噪的理由）。
            // 分桶後這一類是這一桶的副產品：同桶內報表行查不到我方，就是孤兒，不需要獨立通道。
            if (await RecordAsync(
                ReconciliationDiscrepancy.RemoteOnly(line.PspTransactionId, new Money(line.AmountMinorUnit, line.Currency), batchDate, clock.UtcNow),
                cancellationToken))
            {
                remoteOnly++;
            }
        }

        return new BucketCounts(matched, localOnly, remoteOnly, amountMismatch);
    }

    /// <summary>
    /// 逐筆寫入＋逐筆提交，讓 UNIQUE 鍵衝突（批次重跑撞到先前已記錄的同一筆差異）只影響這一筆、
    /// 不拖垮整批——跟 CreateDisputeHandler 的 UNIQUE-then-catch 是同一套模式。
    /// **回傳值是這筆是否為新寫入**——呼叫端靠它決定要不要把對應的統計計數加一；
    /// 批次重跑重新偵測到「已經記過的同一筆差異」不該被算成一筆新事件（見單元測試「批次重跑同一筆差異不會重複寫入」）。
    /// </summary>
    private async Task<bool> RecordAsync(ReconciliationDiscrepancy discrepancy, CancellationToken cancellationToken)
    {
        reconciliationRepository.Add(discrepancy);

        try
        {
            await unitOfWork.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException)
        {
            reconciliationRepository.Discard(discrepancy);
            return false;
        }
    }

    private readonly record struct BucketCounts(int Matched, int LocalOnly, int RemoteOnly, int AmountMismatch);
}
