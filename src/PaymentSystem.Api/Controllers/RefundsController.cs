using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.CompleteRefund;
using PaymentSystem.Api.Features.Commands.CreateRefund;
using PaymentSystem.Api.Filters;
using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// Controller 只做 HTTP In/Out，比照 PaymentsController 的分工。
/// </summary>
[ApiController]
[Route("refunds")]
public class RefundsController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// 申請退款。跟 capture 一樣要求 <c>Idempotency-Key</c>——客戶端逾時重送是常態。
    /// 這一步只佔用額度、建立 Pending 記錄，**不代表退款已經完成**。
    /// </summary>
    [HttpPost("payments/{paymentId}")]
    [Idempotent(IdempotencyOperations.Refund)]
    public async Task<IActionResult> Create(Guid paymentId, [FromBody] CreateRefundRequest request)
    {
        string key = Request.Headers[IdempotentAttribute.HeaderName]!;

        CreateRefundResult result = await mediator.Send(
            new CreateRefundCommand(paymentId, request.AmountMinorUnit, request.Currency, key));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }

    /// <summary>
    /// 退款結果確認。**這裡沒有真正的 webhook 端點**——目前系統沒有接真實 PSP，
    /// 這是那個未來 webhook 會做的事的手動觸發版本（見 CompleteRefundCommand 上的說明）。
    /// </summary>
    [HttpPost("{refundId}/complete")]
    public async Task<IActionResult> Complete(Guid refundId, [FromBody] CompleteRefundRequest request)
    {
        CompleteRefundResult result = await mediator.Send(new CompleteRefundCommand(refundId, request.Succeeded));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }
}

public record CreateRefundRequest(long AmountMinorUnit, string Currency);

public record CompleteRefundRequest(bool Succeeded);
