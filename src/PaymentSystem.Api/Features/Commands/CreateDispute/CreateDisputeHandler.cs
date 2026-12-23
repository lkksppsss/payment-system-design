using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Disputes;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.CreateDispute;

/// <summary>
/// 建立爭議：把 Payment 疊上既有的 IsOnHold/HoldReason 旗標（的擴充口，
/// 不新增頂層狀態），建一筆 Pending 的 Dispute。**這一步不記 LedgerTransaction**——
/// 錢會不會真的被扣，要等 ResolveDisputeHandler 收到卡組織的判定結果。
/// </summary>
public class CreateDisputeHandler(
    IPaymentRepository paymentRepository,
    IDisputeRepository disputeRepository,
    IUnitOfWork unitOfWork) : IRequestHandler<CreateDisputeCommand, CreateDisputeResult>
{
    private const int MaxAttempts = 3;

    public async Task<CreateDisputeResult> Handle(CreateDisputeCommand request, CancellationToken cancellationToken)
    {
        Payment? payment = paymentRepository.GetByPublicId(request.PaymentPublicId);
        if (payment is null)
        {
            return new CreateDisputeResult(false, null, "Payment not found");
        }

        // UNIQUE constraint（DisputeConfiguration）是最後防線；這裡先查一次給友善錯誤訊息，
        // 沒查到不代表一定能建立成功——兩個請求真的同時到達時，仍然要靠 DB 層的 UNIQUE 擋下其中一個。
        if (disputeRepository.GetByPaymentId(payment.Id) is not null)
        {
            return new CreateDisputeResult(false, null, $"Payment {payment.PublicId} already has a dispute");
        }

        var amount = new Money(request.AmountMinorUnit, request.Currency);
        var fee = new Money(request.FeeAmountMinorUnit, request.Currency);

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (!payment.SetOnHold(true, "Dispute"))
            {
                return new CreateDisputeResult(false, null, $"Cannot place payment {payment.PublicId} on hold from status {payment.Status}");
            }

            paymentRepository.Save(payment);

            var dispute = new Dispute(payment.Id, amount, fee, request.EvidenceDueBy);
            disputeRepository.Add(dispute);

            try
            {
                await unitOfWork.SaveChangesAsync();
                return new CreateDisputeResult(true, dispute.PublicId, null);
            }
            catch (DbUpdateConcurrencyException)
            {
                disputeRepository.Discard(dispute);
                await paymentRepository.ReloadAsync(payment);
                continue;
            }
            catch (DbUpdateException)
            {
                // 兩個「建立爭議」的請求真的同時到達，UNIQUE constraint 擋下其中一個——
                // 這不是並發權杖能解決的衝突（Dispute 是全新的一筆，沒有版本可比），
                // 誠實回錯誤，不重試（重試只會再撞一次同樣的約束）。
                disputeRepository.Discard(dispute);
                return new CreateDisputeResult(false, null, $"Payment {payment.PublicId} already has a dispute");
            }
        }

        return new CreateDisputeResult(false, null, "Too many concurrent update conflicts, please retry");
    }
}
