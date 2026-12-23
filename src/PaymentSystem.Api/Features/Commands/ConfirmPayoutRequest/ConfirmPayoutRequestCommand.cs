using MediatR;

namespace PaymentSystem.Api.Features.Commands.ConfirmPayoutRequest;

/// <summary>
/// 撥款結果確認（design/07-merchant-payout.md）。**這裡沒有真正的信託銀行回饋通道**——
/// 這系統沒有真實 PSP／銀行可接，跟 Refund/Dispute 的手動端點同一種分工。
/// </summary>
public record ConfirmPayoutRequestCommand(Guid PayoutRequestPublicId, bool Succeeded) : IRequest<ConfirmPayoutRequestResult>;

public record ConfirmPayoutRequestResult(bool Success, string? ErrorMessage);
