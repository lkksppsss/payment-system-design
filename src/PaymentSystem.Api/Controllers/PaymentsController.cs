using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.AuthorizePayment;
using PaymentSystem.Api.Features.Commands.CapturePayment;
using PaymentSystem.Api.Features.Commands.ExpireAuthorizations;
using PaymentSystem.Api.Features.Commands.VoidPayment;
using PaymentSystem.Api.Features.Queries.GetPayment;
using PaymentSystem.Api.Filters;
using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// Controller 只做 HTTP In/Out。每個動作的邏輯在 Features/Commands 或 Features/Queries
/// 底下自己的資料夾裡，一個 API 一個資料夾。
/// </summary>
[ApiController]
[Route("payments")]
public class PaymentsController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// 建立付款＋授權（design/01-funds-flow.md §1，2026-09-17補——這系統原本沒有這個端點，
    /// `Payment` 只能在測試裡憑空生出來）。同樣要求 <c>Idempotency-Key</c>：授權是同步呼叫，
    /// 客戶端逾時不知道 PSP 到底處理了沒，需要能安全重試。
    /// </summary>
    [HttpPost]
    [Idempotent(IdempotencyOperations.Authorize)]
    public async Task<IActionResult> Authorize([FromBody] AuthorizePaymentRequest request)
    {
        string key = Request.Headers[IdempotentAttribute.HeaderName]!;

        AuthorizePaymentResult result = await mediator.Send(
            new AuthorizePaymentCommand(request.MerchantPublicId, request.AmountMinorUnit, request.Currency, request.FeeAmountMinorUnit, key));

        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// 請款。<c>Idempotency-Key</c> 是必填 header（ADR-003）——收單 API 的客戶端逾時重送是常態，
    /// 沒有這個 key 就無法安全重試。
    /// <c>[Idempotent]</c> 是第一層防線（Redis 擋並發）；第二層在 handler 裡。
    /// </summary>
    [HttpPost("{id}/capture")]
    [Idempotent(IdempotencyOperations.Capture)]
    public async Task<IActionResult> Capture(Guid id)
    {
        string key = Request.Headers[IdempotentAttribute.HeaderName]!;

        CapturePaymentResult result = await mediator.Send(new CapturePaymentCommand(id, key));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }

    /// <summary>
    /// 主動取消（2026-09-18，補 `Voided` 零呼叫路徑缺口）。只有未 capture、未被凍結的授權能取消——
    /// 條件跟過期釋放排程共用同一個 <see cref="Domain.Payments.Payment.TryTransitionTo"/> 判斷。
    /// </summary>
    [HttpPost("{id}/void")]
    [Idempotent(IdempotencyOperations.Void)]
    public async Task<IActionResult> Void(Guid id)
    {
        string key = Request.Headers[IdempotentAttribute.HeaderName]!;

        VoidPaymentResult result = await mediator.Send(new VoidPaymentCommand(id, key));

        return result.Success ? Ok(result) : BadRequest(result.ErrorMessage);
    }

    /// <summary>
    /// 手動觸發過期授權釋放（2026-10-21，維運與端到端驗證用）。**排程本身走 <c>Jobs/AuthorizationExpiryJob.cs</c>**
    /// （每日 09:00），這個端點跟 <c>ReconciliationController.Run</c> 同一種分工：給「補跑」與驗證分批游標用。
    /// </summary>
    [HttpPost("expire-authorizations")]
    public async Task<IActionResult> ExpireAuthorizations()
    {
        ExpireAuthorizationsResult result = await mediator.Send(new ExpireAuthorizationsCommand());
        return Ok(result);
    }

    /// <summary>查詢單筆付款狀態。GET 天生冪等，不需要那兩層。</summary>
    [HttpGet("{id}")]
    public async Task<IActionResult> Get(Guid id)
    {
        PaymentView? view = await mediator.Send(new GetPaymentQuery(id));

        return view is null ? NotFound() : Ok(view);
    }
}

/// <summary>`MerchantPublicId`：商家的對外識別（<c>Merchant.PublicId</c>）。</summary>
public record AuthorizePaymentRequest(Guid MerchantPublicId, long AmountMinorUnit, string Currency, long FeeAmountMinorUnit);
