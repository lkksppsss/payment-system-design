using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Refunds;

namespace PaymentSystem.Api.Features.Commands.CompleteRefund;

/// <summary>
/// 退款結果確認（design/05-refund.md）。**分錄在這裡才記，不是 CreateRefund 那一步**——
/// Pending 代表還不知道結果，錢實際上還沒動。
///
/// <see cref="Refund.RowVersion"/>（2026-09-15）保護的是：兩筆重複的「確認結果」同時到達
/// （比照真實 webhook 可能重送）——沒有這個權杖，兩邊都會在記憶體裡讀到 Status=Pending、
/// 都通過 TryTransitionTo，就會對同一筆 Refund 建出兩筆 LedgerTransaction，雙重入帳，
/// 跟的 capture 競態同一類問題，見 design/04-concurrent-capture-protection.md。
/// </summary>
public class CompleteRefundHandler(
    IPaymentRepository paymentRepository,
    IRefundRepository refundRepository,
    ILedgerRepository ledgerRepository,
    IUnitOfWork unitOfWork) : IRequestHandler<CompleteRefundCommand, CompleteRefundResult>
{
    private const int MaxAttempts = 3;

    public async Task<CompleteRefundResult> Handle(CompleteRefundCommand request, CancellationToken cancellationToken)
    {
        Refund? refund = refundRepository.GetByPublicId(request.RefundPublicId);
        if (refund is null)
        {
            return new CompleteRefundResult(false, "Refund not found");
        }

        var target = request.Succeeded ? RefundStatus.Succeeded : RefundStatus.Failed;

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (!refund.TryTransitionTo(target))
            {
                // 重讀後如果 Status 已經是目標狀態，代表贏家已經幫你達成了要的結果
                // （effectively-once，跟 CapturePaymentHandler 的並發衝突分流同一個精神）；
                // 否則就是真的已經被解決成別的結果，或本來就不是 Pending。
                return refund.Status == target
                    ? new CompleteRefundResult(true, null)
                    : new CompleteRefundResult(false, $"Refund {refund.PublicId} already resolved (status={refund.Status})");
            }

            refundRepository.Save(refund);

            // 不管成功或失敗這條分支都要有 Payment——成功要拿 MerchantId 掛上
            // merchant-payable 分錄（分錄不能只靠 PaymentId 事後 join，見 LedgerEntry.MerchantId
            // 類別註解），失敗則沿用原本「歸還退款額度」的用途。
            Payment? payment = paymentRepository.GetById(refund.PaymentId);
            if (payment is null)
            {
                return new CompleteRefundResult(false, "Payment not found while completing refund");
            }

            LedgerTransaction? transaction = null;

            if (request.Succeeded)
            {
                // Debit merchant-payable / Credit psp-clearing-account——capture那筆(Debit psp-clearing/
                // Credit merchant-payable)的反向，platform-fee-revenue不動(手續費不退，2026-09-15拍板)。
                // SourceType/SourceId 指向 Refund 本身，不是 Payment，讓多筆部分退款能各自追溯。
                transaction = LedgerTransaction.Create("Refund", refund.Id, new List<LedgerEntry> {
                    LedgerEntry.Debit("merchant-payable", refund.Amount, refund.PaymentId, payment.MerchantId),
                    LedgerEntry.Credit("psp-clearing-account", refund.Amount, refund.PaymentId),
                });
                ledgerRepository.Add(transaction);
            }
            else
            {
                // 失敗：把 CreateRefundHandler 佔用的額度對稱歸還，讓這筆額度能被重新申請。
                payment.ReleaseRefundReservation(refund.Amount);
                paymentRepository.Save(payment);
            }

            try
            {
                await unitOfWork.SaveChangesAsync();
                return new CompleteRefundResult(true, null);
            }
            catch (DbUpdateConcurrencyException)
            {
                // 兩個都可能是衝突來源（Refund.RowVersion 或 Payment.RowVersion），
                // 兩個都重讀才能保證下一輪迴圈是從乾淨的當下狀態出發，不是只重讀猜對的那一個。
                if (transaction is not null)
                {
                    ledgerRepository.Discard(transaction);
                }

                await refundRepository.ReloadAsync(refund);
                if (payment is not null)
                {
                    await paymentRepository.ReloadAsync(payment);
                }

                continue;
            }
        }

        return new CompleteRefundResult(false, "Too many concurrent update conflicts, please retry");
    }
}
