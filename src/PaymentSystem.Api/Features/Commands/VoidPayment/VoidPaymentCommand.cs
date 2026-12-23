using MediatR;

namespace PaymentSystem.Api.Features.Commands.VoidPayment;

/// <summary>
/// 主動取消一筆未 capture 的授權（2026-09-18，補 `Voided` 零呼叫路徑缺口）。
/// 需要 <see cref="IdempotencyKey"/>——跟 Capture 同理，客戶端逾時不知道有沒有成功，
/// 要能安全重試。
/// </summary>
public record VoidPaymentCommand(Guid PaymentPublicId, string IdempotencyKey) : IRequest<VoidPaymentResult>;

public record VoidPaymentResult(bool Success, string? ErrorMessage);
