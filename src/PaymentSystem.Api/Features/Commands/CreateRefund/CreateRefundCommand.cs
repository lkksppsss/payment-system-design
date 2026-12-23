using MediatR;

namespace PaymentSystem.Api.Features.Commands.CreateRefund;

public record CreateRefundCommand(Guid PaymentPublicId, long AmountMinorUnit, string Currency, string IdempotencyKey)
    : IRequest<CreateRefundResult>;

/// <summary>`RefundId` 是對外的 <c>Refund.PublicId</c>。</summary>
public record CreateRefundResult(bool Success, Guid? RefundId, string? ErrorMessage);
