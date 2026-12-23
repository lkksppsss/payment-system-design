using MediatR;

namespace PaymentSystem.Api.Features.Commands.CompleteRefund;

/// <summary>
/// 站在「PSP 確認退款結果」這個角色的輸入。**這裡沒有真正的 webhook 端點**——
/// 目前系統沒有接真實 PSP，這個 command 是那個未來 webhook 會做的事的手動觸發版本，
/// 比照 design/05-refund.md／05-dispute-chargeback.md 目前也還沒有真實 webhook 基礎設施。
/// </summary>
public record CompleteRefundCommand(Guid RefundPublicId, bool Succeeded) : IRequest<CompleteRefundResult>;

public record CompleteRefundResult(bool Success, string? ErrorMessage);
