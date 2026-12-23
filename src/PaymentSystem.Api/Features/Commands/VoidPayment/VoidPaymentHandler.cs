using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.VoidPayment;

/// <summary>
/// 主動取消（design/01-funds-flow.md）。沒有 ledger 分錄——`Voided` 代表錢從沒真的動過，
/// 跟 Capture 不同，這裡的並發重試單純是為了 <see cref="Payment.RowVersion"/> CAS 保護
/// （例如取消跟 AML 凍結 webhook 同時打進來），不是為了保護分錄。
/// </summary>
public class VoidPaymentHandler(
    IPaymentRepository paymentRepository,
    IdempotencyGuard idempotency,
    IUnitOfWork unitOfWork) : IRequestHandler<VoidPaymentCommand, VoidPaymentResult>
{
    private const int MaxAttempts = 3;

    public async Task<VoidPaymentResult> Handle(VoidPaymentCommand request, CancellationToken cancellationToken)
    {
        Payment? payment = paymentRepository.GetByPublicId(request.PaymentPublicId);
        if (payment is null)
        {
            return new VoidPaymentResult(false, "Payment not found");
        }

        var scope = new IdempotencyScope(payment.MerchantId, IdempotencyOperations.Void, request.IdempotencyKey);
        VoidPaymentResult? replay = idempotency.CheckOrStart<VoidPaymentResult>(scope, request);
        if (replay is not null)
        {
            return replay;
        }

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (!payment.TryTransitionTo(PaymentStatus.Voided))
            {
                // 常見原因：Status 已經不是 Authorized，或 IsOnHold 中（比照 Capture 的做法，
                // 先給友善訊息，不假裝成功）。
                return await Finish(scope, new VoidPaymentResult(
                    false, $"Cannot void from status {payment.Status}{(payment.IsOnHold ? " (on hold)" : "")}"));
            }

            paymentRepository.Save(payment);

            try
            {
                return await Finish(scope, new VoidPaymentResult(true, null));
            }
            catch (DbUpdateConcurrencyException)
            {
                // 跟 CapturePaymentHandler 同一套判斷（見 design/04-concurrent-capture-protection.md）：
                // 衝突不代表這次一定失敗，可能只是別的請求（如 AML 凍結 webhook）剛好也在動這一筆。
                await paymentRepository.ReloadAsync(payment);

                switch (payment.Status)
                {
                    case PaymentStatus.Voided:
                        // 另一個帶不同 key 的取消請求贏了——effectively-once：不重做，直接回成功。
                        return await Finish(scope, new VoidPaymentResult(true, null));

                    case PaymentStatus.Authorized when payment.IsOnHold:
                        return await Finish(scope, new VoidPaymentResult(false, "Payment is on hold, cannot void"));

                    case PaymentStatus.Authorized:
                        // 狀態仍可取消——衝突是不相干的欄位競態，重試本輪迴圈。
                        continue;

                    default:
                        return await Finish(scope, new VoidPaymentResult(false, $"Cannot void from status {payment.Status}"));
                }
            }
        }

        return await Finish(scope, new VoidPaymentResult(false, "Too many concurrent update conflicts, please retry"));
    }

    private async Task<VoidPaymentResult> Finish(IdempotencyScope scope, VoidPaymentResult result)
    {
        idempotency.Complete(scope, result);
        await unitOfWork.SaveChangesAsync();
        return result;
    }
}
