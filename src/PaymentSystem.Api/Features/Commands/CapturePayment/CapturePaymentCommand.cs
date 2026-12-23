using MediatR;

namespace PaymentSystem.Api.Features.Commands.CapturePayment;

public record CapturePaymentCommand(Guid PaymentPublicId, string IdempotencyKey) : IRequest<CapturePaymentResult>;

public record CapturePaymentResult(bool Success, string? ErrorMessage);
