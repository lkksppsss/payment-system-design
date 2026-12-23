using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.ConfirmPayoutRequest;
using PaymentSystem.Api.Features.Commands.CreatePayoutRequest;
using PaymentSystem.Api.Filters;
using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// Controller 只做 HTTP In/Out，比照 RefundsController 的分工（design/07-merchant-payout.md）。
/// </summary>
[ApiController]
[Route("payouts")]
public class PayoutsController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// 申請撥款。跟 refund/capture 一樣要求 <c>Idempotency-Key</c>。
    /// 這一步只佔用額度、建立 Pending 記錄，**不代表撥款已經完成**。
    /// </summary>
    [HttpPost]
    [Idempotent(IdempotencyOperations.Payout)]
    public async Task<IActionResult> Create([FromBody] CreatePayoutRequestRequest request)
    {
        string key = Request.Headers[IdempotentAttribute.HeaderName]!;

        CreatePayoutRequestResult result = await mediator.Send(
            new CreatePayoutRequestCommand(request.MerchantPublicId, request.AmountMinorUnit, request.Currency, key));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }

    /// <summary>
    /// 撥款結果確認。**這裡沒有真正的信託銀行回饋通道**——這系統沒有真實銀行可接，
    /// 是那個未來會做的事的手動觸發版本，比照 RefundsController.Complete 的分工說明。
    /// </summary>
    [HttpPost("{payoutRequestId}/confirm")]
    public async Task<IActionResult> Confirm(Guid payoutRequestId, [FromBody] ConfirmPayoutRequestRequest request)
    {
        ConfirmPayoutRequestResult result = await mediator.Send(new ConfirmPayoutRequestCommand(payoutRequestId, request.Succeeded));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }
}

public record CreatePayoutRequestRequest(Guid MerchantPublicId, long AmountMinorUnit, string Currency);

public record ConfirmPayoutRequestRequest(bool Succeeded);
