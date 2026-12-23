using MediatR;

namespace PaymentSystem.Api.Features.Commands.AuthorizePayment;

public record AuthorizePaymentCommand(
    Guid MerchantPublicId, long AmountMinorUnit, string Currency, long FeeAmountMinorUnit, string IdempotencyKey)
    : IRequest<AuthorizePaymentResult>;

/// <summary>`PaymentId` 是對外的 <c>Payment.PublicId</c>（內部 bigint Id 絕不進回應）。</summary>
public record AuthorizePaymentResult(bool Success, Guid? PaymentId, string? ErrorMessage);
