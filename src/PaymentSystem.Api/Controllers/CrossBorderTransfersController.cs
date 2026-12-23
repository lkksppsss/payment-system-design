using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.CrossBorder;
using PaymentSystem.Api.Filters;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.CrossBorder;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// 跨境出款（design/09-cross-border-payout-diff.md）。Controller 只做 HTTP In/Out。
/// 入帳、銀行回報、法遵裁決在這個系統沒有真實外部通道，是手動觸發版本（比照 PayoutsController.Confirm）。
/// </summary>
[ApiController]
[Route("cross-border-transfers")]
public class CrossBorderTransfersController(IMediator mediator) : ControllerBase
{
    [HttpPost]
    [Idempotent(IdempotencyOperations.CrossBorderCreate)]
    public Task<IActionResult> Create([FromBody] CreateCrossBorderTransferRequest r) =>
        Run(new CreateCrossBorderTransferCommand(r.Mode, r.AmountMinorUnit, r.SourceCurrency, r.TargetCurrency, r.QuoteValidityMinutes, r.ToleranceMinorUnit,
            (long)HttpContext.Items[IdempotentAttribute.MerchantScopeItem]!, Request.Headers[IdempotentAttribute.HeaderName]!));

    [HttpPost("incoming-funds")]
    public Task<IActionResult> ReceiveFunds([FromBody] ReceiveFundsRequest r) =>
        Run(new ReceiveCrossBorderFundsCommand(r.BankReference, r.AmountMinorUnit, r.Currency));

    [HttpPost("{id}/dispatch")]
    public Task<IActionResult> Dispatch(Guid id) => Run(new DispatchCrossBorderTransferCommand(id));

    [HttpPost("{id}/resolve-unknown")]
    public Task<IActionResult> ResolveUnknown(Guid id) => Run(new ResolveUnknownTransferCommand(id));

    [HttpPost("{id}/delivered")]
    public Task<IActionResult> Delivered(Guid id) => Run(new ConfirmCrossBorderDeliveryCommand(id));

    [HttpPost("{id}/returned")]
    public Task<IActionResult> Returned(Guid id, [FromBody] ReturnRequest r) => Run(new ReturnCrossBorderTransferCommand(id, r.Reason, r.ReturnFeeTargetMinorUnit));

    [HttpPost("{id}/refund")]
    public Task<IActionResult> RequestRefund(Guid id) => Run(new RequestCrossBorderRefundCommand(id));

    [HttpPost("{id}/refund/complete")]
    public Task<IActionResult> CompleteRefund(Guid id) => Run(new CompleteCrossBorderRefundCommand(id));

    [HttpPost("{id}/compliance-decision")]
    public Task<IActionResult> ComplianceDecisionEndpoint(Guid id, [FromBody] ComplianceDecisionRequest r) =>
        Run(new ResolveComplianceHoldCommand(id, r.Decision));

    private async Task<IActionResult> Run(IRequest<CrossBorderResult> command)
    {
        CrossBorderResult result = await mediator.Send(command);
        return result.Success ? Ok(result) : BadRequest(result);
    }
}

public record CreateCrossBorderTransferRequest(
    TransferMode Mode, long AmountMinorUnit, string SourceCurrency, string TargetCurrency,
    int QuoteValidityMinutes, long ToleranceMinorUnit);

public record ReceiveFundsRequest(string BankReference, long AmountMinorUnit, string Currency);

public record ReturnRequest(BankReturnReason Reason, long ReturnFeeTargetMinorUnit = 0);

public record ComplianceDecisionRequest(ComplianceDecision Decision);
