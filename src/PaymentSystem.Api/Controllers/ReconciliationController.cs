using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.RunReconciliation;
using PaymentSystem.Domain.Reconciliation;
using PaymentSystem.Infrastructure.Reconciliation;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// Controller 只做 HTTP In/Out，比照其他 Controller 的分工。這裡的端點是**維運與測試用途**，
/// 不是本課設計的正式對帳觸發路徑——真正的觸發是排程（<c>Jobs/ReconciliationJob.cs</c>）。
/// </summary>
[ApiController]
[Route("reconciliation")]
public class ReconciliationController(IMediator mediator, ReconciliationReportOverrideStore overrideStore) : ControllerBase
{
    /// <summary>
    /// 手動觸發某天的對帳批次。**排程本身走 <c>Jobs/ReconciliationJob.cs</c>**——這個端點是給
    /// 端到端驗證與維運「補跑某天」用的手動觸發版本，比照 RefundsController.Complete 的分工說明
    /// （這系統沒有真實 webhook 端點，手動端點取代它）。
    /// </summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run([FromQuery] DateOnly date)
    {
        RunReconciliationResult result = await mediator.Send(new RunReconciliationCommand(date));
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// 塞一份自訂 PSP 報表，取代 <c>StubPspSettlementReportClient</c> 預設的「原樣回聲」行為。
    /// 這系統沒有真實 PSP 可接，端到端驗證三種差異路徑（LocalOnly／RemoteOnly／AmountMismatch）
    /// 要靠這個端點手動構造情境——**不是正式對帳流程的一部分**，只在驗證時使用。
    /// </summary>
    [HttpPost("test/report")]
    public IActionResult SeedReport([FromQuery] DateOnly date, [FromBody] SeedReportRequest request)
    {
        List<PspSettlementLine> lines = request.Lines
            .Select(l => new PspSettlementLine(l.PspTransactionId, l.AmountMinorUnit, l.Currency))
            .ToList();

        var report = new PspSettlementReport(
            request.DeclaredLineCount ?? lines.Count,
            request.DeclaredTotalAmountMinorUnit ?? lines.Sum(l => l.AmountMinorUnit),
            lines.Count > 0 ? lines[0].Currency : "TWD",
            lines);

        overrideStore.Set(date, report);
        return Ok();
    }
}

public record SeedReportLine(string PspTransactionId, long AmountMinorUnit, string Currency);

/// <summary>
/// <paramref name="DeclaredLineCount"/>／<paramref name="DeclaredTotalAmountMinorUnit"/> 不填時
/// 預設等於 <paramref name="Lines"/> 實際算出來的值（完整性檢查會通過）；故意填不一致的值
/// 就是在模擬「報表殘缺」的測試情境。
/// </summary>
public record SeedReportRequest(List<SeedReportLine> Lines, int? DeclaredLineCount, long? DeclaredTotalAmountMinorUnit);
