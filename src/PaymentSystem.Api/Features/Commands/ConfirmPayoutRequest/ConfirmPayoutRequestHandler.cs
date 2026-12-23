using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Api.Features.Commands.ConfirmPayoutRequest;

/// <summary>
/// 撥款結果確認（design/07-merchant-payout.md）。**分錄在這裡才記，不是 CreatePayoutRequest
/// 那一步**——Pending 代表信託銀行還沒確認，錢實際上還沒動，跟 CompleteRefundHandler 同一個原則。
///
/// <see cref="PayoutRequest.RowVersion"/> 保護的是兩筆重複的「確認結果」同時到達，防雙重入帳，
/// 跟 CompleteRefundHandler 同一套機制。
/// </summary>
public class ConfirmPayoutRequestHandler(
    IPayoutRequestRepository payoutRequestRepository,
    IPayoutReservationRepository reservationRepository,
    ILedgerRepository ledgerRepository,
    IUnitOfWork unitOfWork) : IRequestHandler<ConfirmPayoutRequestCommand, ConfirmPayoutRequestResult>
{
    private const int MaxAttempts = 3;

    public async Task<ConfirmPayoutRequestResult> Handle(ConfirmPayoutRequestCommand request, CancellationToken cancellationToken)
    {
        PayoutRequest? payoutRequest = payoutRequestRepository.GetByPublicId(request.PayoutRequestPublicId);
        if (payoutRequest is null)
        {
            return new ConfirmPayoutRequestResult(false, "PayoutRequest not found");
        }

        var target = request.Succeeded ? PayoutStatus.Succeeded : PayoutStatus.Failed;

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (!payoutRequest.TryTransitionTo(target))
            {
                // 重讀後如果 Status 已經是目標狀態，代表贏家已經幫你達成了要的結果
                // （effectively-once，跟 CompleteRefundHandler 同一個精神）；
                // 否則就是真的已經被解決成別的結果，或本來就不是 Pending。
                return payoutRequest.Status == target
                    ? new ConfirmPayoutRequestResult(true, null)
                    : new ConfirmPayoutRequestResult(false, $"PayoutRequest {payoutRequest.PublicId} already resolved (status={payoutRequest.Status})");
            }

            payoutRequestRepository.Save(payoutRequest);

            // Succeeded／Failed 都要釋放佔用（design/07-merchant-payout.md「為何這樣選」）：
            // Succeeded 那一刻 Ledger 真實加總已經反映這筆錢減少，Reserved 若不同步釋放，
            // 下次算可用餘額會被重複扣一次。
            PayoutReservation reservation = await reservationRepository.GetOrCreateAsync(payoutRequest.MerchantId, payoutRequest.Currency);
            reservation.Release(payoutRequest.Amount);
            reservationRepository.Save(reservation);

            LedgerTransaction? transaction = null;
            if (request.Succeeded)
            {
                // Debit merchant-payable / Credit psp-clearing-account——跟 Refund 分錄方向一樣，
                // 只是錢的去向不同（商家銀行帳戶，不是消費者）。SourceType/SourceId 指向
                // PayoutRequest 本身，不掛 PaymentId——這筆撥款不對應單一 Payment，
                // 但仍要掛 MerchantId：這正是 join 不回 Payment 那個反例本身。
                transaction = LedgerTransaction.Create("PayoutRequest", payoutRequest.Id, new List<LedgerEntry> {
                    LedgerEntry.Debit("merchant-payable", payoutRequest.Amount, merchantId: payoutRequest.MerchantId),
                    LedgerEntry.Credit("psp-clearing-account", payoutRequest.Amount),
                });
                ledgerRepository.Add(transaction);
            }

            try
            {
                await unitOfWork.SaveChangesAsync();
                return new ConfirmPayoutRequestResult(true, null);
            }
            catch (DbUpdateConcurrencyException)
            {
                // PayoutRequest.RowVersion 或 PayoutReservation.RowVersion 都可能是衝突來源，
                // 兩個都重讀才能保證下一輪迴圈是從乾淨的當下狀態出發——跟 CompleteRefundHandler 同一套模式。
                if (transaction is not null)
                {
                    ledgerRepository.Discard(transaction);
                }

                await payoutRequestRepository.ReloadAsync(payoutRequest);
                await reservationRepository.ReloadAsync(reservation);
                continue;
            }
        }

        return new ConfirmPayoutRequestResult(false, "Too many concurrent update conflicts, please retry");
    }
}
