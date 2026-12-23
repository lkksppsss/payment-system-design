using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.DeliverOutbox;
using PaymentSystem.Api.Features.Commands.DrainPspSpool;
using PaymentSystem.Api.Features.Commands.ReplayOutbox;
using PaymentSystem.Api.Features.Commands.RunConservationCheck;
using PaymentSystem.Api.Features.Commands.ScanStuckStates;
using PaymentSystem.Api.Features.Commands.SetPayoutGate;
using PaymentSystem.Api.Features.Commands.UnblockMerchantPayouts;
using PaymentSystem.Api.Features.Queries.GetJobHealth;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Infrastructure.Outbox;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// 營運端點（單元 8，design/08-*.md）。Controller 只做 HTTP In/Out。
/// 寫入類端點都是**維運手動操作**：要帶 <c>X-Actor-Type: Operator</c>、<c>X-Actor-Id</c>、URL 編碼的 <c>X-Actor-Note</c>，
/// 這幾個 header 目前是認證層的佔位，見 <see cref="Middleware.ActorMiddleware"/>。
/// </summary>
[ApiController]
[Route("ops")]
public class OpsController(IMediator mediator, IPayoutGate payoutGate, IOutboxRepository outbox, IClock clock) : ControllerBase
{
    /// <summary>
    /// 排程心跳健康度。**任何一支 job 過期（超過 2 倍排程間隔沒有成功）就回 503**，
    /// 外部監控以狀態碼為準；內容列出每支 job 的最後成功時間與最近一輪的輸出。
    /// </summary>
    [HttpGet("jobs/health")]
    public async Task<IActionResult> JobHealth()
    {
        JobHealthReport report = await mediator.Send(new GetJobHealthQuery());
        return StatusCode(report.Healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable, report);
    }

    /// <summary>手動觸發守恆檢查（排程本身在 <c>Jobs/ConservationCheckJob.cs</c>）。</summary>
    [HttpPost("conservation-check")]
    public async Task<IActionResult> RunConservationCheck() => Ok(await mediator.Send(new RunConservationCheckCommand()));

    /// <summary>手動觸發卡住狀態掃描（排程本身在 <c>Jobs/StuckScanJob.cs</c>）。</summary>
    [HttpPost("stuck-scan")]
    public async Task<IActionResult> ScanStuckStates() => Ok(await mediator.Send(new ScanStuckStatesCommand()));

    /// <summary>重新開放被守恆檢查關閉的商家撥款。只有維運能做，說明必填。</summary>
    [HttpPost("merchants/{merchantId}/payouts/unblock")]
    public async Task<IActionResult> UnblockMerchantPayouts(Guid merchantId)
    {
        UnblockMerchantPayoutsResult result = await mediator.Send(new UnblockMerchantPayoutsCommand(merchantId));
        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }

    [HttpGet("payouts/gate")]
    public IActionResult GetPayoutGate() => Ok(new { open = payoutGate.IsOpen, description = payoutGate.Description });

    /// <summary>明確開啟全域撥款。DB 還原後預設是關閉的，要對齊銀行對帳單之後由維運呼叫這裡。</summary>
    [HttpPost("payouts/gate/open")]
    public async Task<IActionResult> OpenPayoutGate() => ToResponse(await mediator.Send(new SetPayoutGateCommand(Open: true)));

    [HttpPost("payouts/gate/close")]
    public async Task<IActionResult> ClosePayoutGate() => ToResponse(await mediator.Send(new SetPayoutGateCommand(Open: false)));

    /// <summary>
    /// Outbox 整體指標：最老待送事件存活時間、重送中筆數、死信深度與涉及商家數。
    /// 商家端點壞掉時 <c>oldestPendingAgeSeconds</c> 會單調上升——看這個，不是看單筆。
    /// </summary>
    [HttpGet("outbox/stats")]
    public async Task<IActionResult> OutboxStats() => Ok(await outbox.GetStatsAsync(clock.UtcNow));

    /// <summary>手動搬運一批（排程本身在 <c>Jobs/OutboxRelayJob.cs</c>，每 30 秒）。</summary>
    [HttpPost("outbox/deliver")]
    public async Task<IActionResult> DeliverOutbox() => Ok(await mediator.Send(new DeliverOutboxCommand()));

    /// <summary>重放單一死信事件。只有維運能做，說明必填。</summary>
    [HttpPost("outbox/events/{eventId}/replay")]
    public async Task<IActionResult> ReplayEvent(Guid eventId) => ToResponse(await mediator.Send(new ReplayOutboxCommand(eventId, null)));

    /// <summary>重放某商家的全部死信（商家端點修好之後的標準補救）。</summary>
    [HttpPost("outbox/merchants/{merchantId}/replay")]
    public async Task<IActionResult> ReplayMerchant(Guid merchantId) => ToResponse(await mediator.Send(new ReplayOutboxCommand(null, merchantId)));

    /// <summary>
    /// **僅供開發與端到端驗證**：設定佔位商家端點的回應碼（0＝連線失敗，200＝成功，503＝端點壞掉……），
    /// 讓驗證能模擬「商家端點壞掉／恢復」。
    /// </summary>
    [HttpPost("outbox/test-stub/{statusCode:int}")]
    public IActionResult SetStubStatus(int statusCode, [FromServices] MerchantWebhookStubSettings settings)
    {
        settings.StatusCode = statusCode;
        return Ok(new { statusCode });
    }

    /// <summary>手動補寫 PSP 結果暫存區（排程本身在 <c>Jobs/PspSpoolDrainJob.cs</c>，每分鐘）。</summary>
    [HttpPost("spool/drain")]
    public async Task<IActionResult> DrainSpool() => Ok(await mediator.Send(new DrainPspSpoolCommand()));

    private IActionResult ToResponse(ReplayOutboxResult result) => result.Success ? Ok(result) : BadRequest(result);

    private IActionResult ToResponse(SetPayoutGateResult result) => result.Success ? Ok(result) : BadRequest(result);
}
