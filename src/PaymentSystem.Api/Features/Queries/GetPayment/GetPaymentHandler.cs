using MediatR;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Queries.GetPayment;

/// <summary>
/// 查詢單筆付款。讀取端不需要冪等（GET 天生冪等）、不需要 UnitOfWork（沒有寫入）——
/// 這就是 Commands 與 Queries 分開放的實際差別，不是為了對稱好看。
/// </summary>
public class GetPaymentHandler(IPaymentRepository paymentRepository) : IRequestHandler<GetPaymentQuery, PaymentView?>
{
    public Task<PaymentView?> Handle(GetPaymentQuery request, CancellationToken cancellationToken)
    {
        Payment? payment = paymentRepository.GetByPublicId(request.PaymentPublicId);
        if (payment is null)
        {
            return Task.FromResult<PaymentView?>(null);
        }

        return Task.FromResult<PaymentView?>(new PaymentView(
            payment.PublicId,
            payment.Status.ToString(),
            payment.IsOnHold,
            payment.Amount.MinorUnit,
            payment.Fee.MinorUnit,
            payment.MerchantNet.MinorUnit,
            payment.Currency));
    }
}
