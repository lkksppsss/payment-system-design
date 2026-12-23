using MediatR;

namespace PaymentSystem.Api.Features.Commands.CreatePayoutRequest;

/// <summary>
/// 商家請款（design/07-merchant-payout.md）。跟 Refund 一樣要求 Idempotency-Key——
/// 這一步只佔用額度、建立 Pending 記錄，不代表撥款已經完成。
/// </summary>
public record CreatePayoutRequestCommand(Guid MerchantPublicId, long AmountMinorUnit, string Currency, string IdempotencyKey)
    : IRequest<CreatePayoutRequestResult>;

/// <summary>`PayoutRequestId` 是對外的 <c>PayoutRequest.PublicId</c>。</summary>
public record CreatePayoutRequestResult(bool Success, Guid? PayoutRequestId, string? ErrorMessage);
