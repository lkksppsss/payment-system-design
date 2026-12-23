using MediatR;

namespace PaymentSystem.Api.Features.Commands.UnblockMerchantPayouts;

/// <summary>重新開放被守恆檢查關閉的商家撥款。**一律人工**：只有維運操作者（說明必填）能執行。</summary>
public record UnblockMerchantPayoutsCommand(Guid MerchantPublicId) : IRequest<UnblockMerchantPayoutsResult>;

public record UnblockMerchantPayoutsResult(bool Success, string? ErrorMessage);
