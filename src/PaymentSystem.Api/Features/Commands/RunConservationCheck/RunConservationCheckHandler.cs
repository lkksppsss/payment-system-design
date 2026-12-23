using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Operations;

namespace PaymentSystem.Api.Features.Commands.RunConservationCheck;

/// <summary>
/// 守恆檢查主邏輯（design/08-conservation-checks.md）。
///
/// 1. 第一輪找出不成立的等式；沒有就結束。
/// 2. **隔一小段時間再測一次，兩輪都不成立的才算數**——檢查期間系統仍在寫入，加總會短暫不等，那是假警報。
/// 3. 確認不成立且能歸屬到商家的，**自動關閉該商家的撥款**（使用者定：誤關可逆、漏擋不可逆）。重開一律人工。
/// 4. **斷路器**：同一輪受影響商家超過 <see cref="MaxAutoBlockedMerchants"/>，不自動關閉任何商家，只最高級告警——
///    這種規模更像檢查本身壞了或系統性事故，不該讓一個檢查程式的 bug 停掉整個平台的撥款。
///    上限 5 是**假設值**（設計卡標「待定」），實際值要看商家量與可承受的誤傷範圍。
/// 5. 無法歸屬到商家的（等式 3：有分錄沒帶 MerchantId）只告警，沒有可關的對象。
///
/// 關閉本身由 DbContext 寫稽核（<c>MerchantHistory</c>，ActorType 取自入口：排程是 Job）。
/// </summary>
public class RunConservationCheckHandler(
    IConservationQueries queries,
    IMerchantRepository merchantRepository,
    IUnitOfWork unitOfWork,
    ILogger<RunConservationCheckHandler> logger) : IRequestHandler<RunConservationCheckCommand, RunConservationCheckResult>
{
    /// <summary>兩輪檢查之間隔多久。測試覆寫成 0。</summary>
    public TimeSpan RecheckDelay { get; init; } = TimeSpan.FromSeconds(30);

    public int MaxAutoBlockedMerchants { get; init; } = 5;

    public async Task<RunConservationCheckResult> Handle(RunConservationCheckCommand request, CancellationToken cancellationToken)
    {
        ConservationReport first = await queries.RunAsync();
        if (first.Findings.Count == 0)
        {
            return new RunConservationCheckResult(first.ItemsChecked, 0, 0, false, 0);
        }

        if (RecheckDelay > TimeSpan.Zero)
        {
            await Task.Delay(RecheckDelay, cancellationToken);
        }

        ConservationReport second = await queries.RunAsync();
        HashSet<(ConservationCheck, long?, string)> firstKeys = first.Findings.Select(f => f.Key).ToHashSet();
        List<ConservationFinding> confirmed = second.Findings.Where(f => firstKeys.Contains(f.Key)).ToList();

        if (confirmed.Count == 0)
        {
            logger.LogInformation("守恆檢查第一輪有 {Count} 條不成立，第二輪全部恢復——判定為並發寫入造成的短暫不等", first.Findings.Count);
            return new RunConservationCheckResult(second.ItemsChecked, 0, 0, false, 0);
        }

        List<ConservationFinding> unattributed = confirmed.Where(f => f.MerchantId is null).ToList();
        foreach (ConservationFinding finding in unattributed)
        {
            logger.LogCritical(
                "守恆檢查：{Check}（{Currency}）不成立且無法歸屬到單一商家——預期 {Expected}、實際 {Actual}。可能有 merchant-payable 分錄漏填 MerchantId，需人工查證",
                finding.Check, finding.Currency, finding.Expected, finding.Actual);
        }

        List<long> affectedMerchants = confirmed.Where(f => f.MerchantId is not null).Select(f => f.MerchantId!.Value).Distinct().ToList();

        if (affectedMerchants.Count > MaxAutoBlockedMerchants)
        {
            logger.LogCritical(
                "守恆檢查斷路器：{Count} 家商家同時不成立（上限 {Max}），不自動關閉任何商家——更像檢查本身壞了或系統性事故，需人工判斷是否全域關閉撥款",
                affectedMerchants.Count, MaxAutoBlockedMerchants);
            return new RunConservationCheckResult(second.ItemsChecked, confirmed.Count, 0, true, unattributed.Count);
        }

        int blocked = 0;
        foreach (long merchantId in affectedMerchants)
        {
            Merchant? merchant = merchantRepository.GetById(merchantId);
            if (merchant is null)
            {
                continue;
            }

            string reason = string.Join("；", confirmed
                .Where(f => f.MerchantId == merchantId)
                .Select(f => $"{f.Check}（{f.Currency}）預期 {f.Expected} 實際 {f.Actual}"));

            if (!merchant.BlockPayouts(reason))
            {
                continue; // 已經是關閉狀態，不覆蓋第一次關閉的原因與時間。
            }

            try
            {
                await unitOfWork.SaveChangesAsync();
                blocked++;
                logger.LogCritical("守恆檢查：自動關閉商家 {MerchantId} 的撥款。{Reason}", merchantId, reason);
            }
            catch (DbUpdateConcurrencyException)
            {
                // 商家資料在這一瞬間被別人改了——下一輪檢查（15 分鐘後）會再處理，不拖垮同一輪的其他商家。
                logger.LogWarning("關閉商家 {MerchantId} 撥款時發生並發衝突，留給下一輪", merchantId);
            }
        }

        return new RunConservationCheckResult(second.ItemsChecked, confirmed.Count, blocked, false, unattributed.Count);
    }
}
