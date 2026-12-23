using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.CreateDispute;
using PaymentSystem.Api.Features.Commands.ResolveDispute;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// Controller 只做 HTTP In/Out，比照 PaymentsController／RefundsController 的分工。
/// 沒有 [Idempotent]——Dispute 天生「一筆 Payment 最多一個」，DB 的 UNIQUE constraint
/// 本身就是去重機制，不像 Refund 需要客戶端提供 Idempotency-Key 來分辨「正常重試」與
/// 「另一次合法的新退款」。
/// </summary>
[ApiController]
[Route("disputes")]
public class DisputesController(IMediator mediator) : ControllerBase
{
    /// <summary>卡組織通知一筆 chargeback。目前沒有真正的 webhook 端點，見 CreateDisputeCommand 說明。</summary>
    [HttpPost("payments/{paymentId}")]
    public async Task<IActionResult> Create(Guid paymentId, [FromBody] CreateDisputeRequest request)
    {
        CreateDisputeResult result = await mediator.Send(new CreateDisputeCommand(
            paymentId, request.AmountMinorUnit, request.FeeAmountMinorUnit, request.Currency, request.EvidenceDueBy));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }

    /// <summary>爭議結果確認。目前沒有真正的 webhook／排程對帳，見 ResolveDisputeCommand 說明。</summary>
    [HttpPost("{disputeId}/resolve")]
    public async Task<IActionResult> Resolve(Guid disputeId, [FromBody] ResolveDisputeRequest request)
    {
        ResolveDisputeResult result = await mediator.Send(new ResolveDisputeCommand(disputeId, request.Won));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }
}

public record CreateDisputeRequest(long AmountMinorUnit, long FeeAmountMinorUnit, string Currency, DateTimeOffset EvidenceDueBy);

public record ResolveDisputeRequest(bool Won);
