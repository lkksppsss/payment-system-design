using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Refunds;

namespace PaymentSystem.Api.Features.Commands.CreateRefund;

/// <summary>
/// 申請退款（design/05-refund.md）。**這一步只佔用額度、建立 Pending 記錄，不記
/// LedgerTransaction**——退款這件事還沒被 PSP 確認，錢實際上還沒動；分錄要等
/// <see cref="CompleteRefund.CompleteRefundHandler"/> 收到結果確認 Succeeded 才記，
/// 跟 capture 的分錄在 Status 確定變 Captured 那一刻才記是同一個原則。
/// </summary>
public class CreateRefundHandler(
    IPaymentRepository paymentRepository,
    IRefundRepository refundRepository,
    IdempotencyGuard idempotency,
    IUnitOfWork unitOfWork) : IRequestHandler<CreateRefundCommand, CreateRefundResult>
{
    /// <summary>跟 CapturePaymentHandler 同一個理由：CAS 衝突不一定是「有人也在退款」，
    /// 可能是不相干的欄位競態，值得重試而非直接回錯誤，但要設上限防病態無窮迴圈。</summary>
    private const int MaxAttempts = 3;

    public async Task<CreateRefundResult> Handle(CreateRefundCommand request, CancellationToken cancellationToken)
    {
        Payment? payment = paymentRepository.GetByPublicId(request.PaymentPublicId);
        if (payment is null)
        {
            return new CreateRefundResult(false, null, "Payment not found");
        }

        var scope = new IdempotencyScope(payment.MerchantId, IdempotencyOperations.Refund, request.IdempotencyKey);
        CreateRefundResult? replay = idempotency.CheckOrStart<CreateRefundResult>(scope, request);
        if (replay is not null)
        {
            return replay;
        }

        var amount = new Money(request.AmountMinorUnit, request.Currency);

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            // TryReserveRefund 本身就是不變量檢查（Captured 狀態／幣別相符／不超過剩餘可退額度），
            // 見 Payment.TryReserveRefund 與 design/05-refund.md 的失敗模式表。
            if (!payment.TryReserveRefund(amount))
            {
                return await Finish(scope, new CreateRefundResult(
                    false, null, $"Cannot refund {amount} from payment {payment.PublicId} (status={payment.Status}, already refunded={payment.AmountRefunded})"));
            }

            paymentRepository.Save(payment);

            var refund = new Refund(payment.Id, amount);
            refundRepository.Add(refund);

            try
            {
                return await Finish(scope, new CreateRefundResult(true, refund.PublicId, null));
            }
            catch (DbUpdateConcurrencyException)
            {
                // 這次的異動（Payment.AmountRefunded 佔用 ＋ 新的 Refund）整批沒有真的寫進去，
                // 撤銷 Refund 避免下一次 SaveChanges 重複嘗試插入，重讀 Payment 現在的真實狀態再重試。
                refundRepository.Discard(refund);
                await paymentRepository.ReloadAsync(payment);
                continue;
            }
        }

        return await Finish(scope, new CreateRefundResult(false, null, "Too many concurrent update conflicts, please retry"));
    }

    private async Task<CreateRefundResult> Finish(IdempotencyScope scope, CreateRefundResult result)
    {
        idempotency.Complete(scope, result);
        await unitOfWork.SaveChangesAsync();
        return result;
    }
}
