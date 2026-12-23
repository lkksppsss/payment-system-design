using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Disputes;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.ResolveDispute;

/// <summary>
/// 爭議結果確認。不管輸贏，Payment 的 OnHold 都解除回 Captured（design/05-dispute-chargeback.md）；
/// 只有 Lost 才記分錄——本金＋固定手續費從 merchant-payable 扣，本金退回 psp-clearing-account，
/// 手續費算進 platform-fee-revenue（**這是本次實作的簡化假設**：現實中這筆錢其實是要付給卡組織的
/// 成本、不是平台真正賺到的收入，正確做法該有一個獨立的「卡組織費用」科目，但目前科目表沒有這個概念，
/// 先沿用既有帳戶記，待之後真的需要分清楚時再拆）。Won 則什麼分錄都不記（design 文件：手續費是否退回
/// 視 PSP 政策而定，待確認，先進不做清單）。
///
/// Dispute.RowVersion（2026-09-15）保護的是 webhook 與排程對帳「同時」判定同一筆結果的競態，
/// 跟 CompleteRefundHandler 的 Refund.RowVersion 同一個理由。
/// </summary>
public class ResolveDisputeHandler(
    IPaymentRepository paymentRepository,
    IDisputeRepository disputeRepository,
    ILedgerRepository ledgerRepository,
    IUnitOfWork unitOfWork) : IRequestHandler<ResolveDisputeCommand, ResolveDisputeResult>
{
    private const int MaxAttempts = 3;

    public async Task<ResolveDisputeResult> Handle(ResolveDisputeCommand request, CancellationToken cancellationToken)
    {
        Dispute? dispute = disputeRepository.GetByPublicId(request.DisputePublicId);
        if (dispute is null)
        {
            return new ResolveDisputeResult(false, "Dispute not found");
        }

        var target = request.Won ? DisputeStatus.Won : DisputeStatus.Lost;

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (!dispute.TryTransitionTo(target))
            {
                // effectively-once：贏家已經達成要的結果就算成功，跟 CompleteRefundHandler 同一個分流。
                return dispute.Status == target
                    ? new ResolveDisputeResult(true, null)
                    : new ResolveDisputeResult(false, $"Dispute {dispute.PublicId} already resolved (status={dispute.Status})");
            }

            disputeRepository.Save(dispute);

            Payment? payment = paymentRepository.GetById(dispute.PaymentId);
            if (payment is null)
            {
                return new ResolveDisputeResult(false, "Payment not found while resolving dispute");
            }

            payment.SetOnHold(false, "Dispute resolved");
            paymentRepository.Save(payment);

            LedgerTransaction? transaction = null;

            if (!request.Won)
            {
                transaction = LedgerTransaction.Create("Dispute", dispute.Id, new List<LedgerEntry> {
                    LedgerEntry.Debit("merchant-payable", dispute.Amount, dispute.PaymentId, payment.MerchantId),
                    LedgerEntry.Debit("merchant-payable", dispute.Fee, dispute.PaymentId, payment.MerchantId),
                    LedgerEntry.Credit("psp-clearing-account", dispute.Amount, dispute.PaymentId),
                    LedgerEntry.Credit("platform-fee-revenue", dispute.Fee, dispute.PaymentId),
                });
                ledgerRepository.Add(transaction);
            }

            try
            {
                await unitOfWork.SaveChangesAsync();
                return new ResolveDisputeResult(true, null);
            }
            catch (DbUpdateConcurrencyException)
            {
                if (transaction is not null)
                {
                    ledgerRepository.Discard(transaction);
                }

                await disputeRepository.ReloadAsync(dispute);
                await paymentRepository.ReloadAsync(payment);
                continue;
            }
        }

        return new ResolveDisputeResult(false, "Too many concurrent update conflicts, please retry");
    }
}
