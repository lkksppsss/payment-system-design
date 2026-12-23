using MediatR;

namespace PaymentSystem.Api.Features.Queries.GetPayment;

public record GetPaymentQuery(Guid PaymentPublicId) : IRequest<PaymentView?>;

/// <summary>
/// 對外的讀取視圖。跟領域模型 <c>Payment</c> 分開，是因為對外契約要能獨立演進——
/// 領域多一個欄位不該自動洩漏給商家，商家要的欄位也不一定是領域關心的。
/// </summary>
public record PaymentView(
    Guid Id, // 對外的 Payment.PublicId，內部 bigint Id 不進回應
    string Status,
    bool IsOnHold,
    long AmountMinorUnit,
    long FeeAmountMinorUnit,
    long MerchantNetMinorUnit,
    string Currency);
