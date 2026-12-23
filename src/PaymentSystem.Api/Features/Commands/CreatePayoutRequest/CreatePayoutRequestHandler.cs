using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Api.Features.Commands.CreatePayoutRequest;

/// <summary>
/// 申請撥款（design/07-merchant-payout.md）。**這一步只佔用額度、建立 Pending 記錄，不記
/// LedgerTransaction**——信託銀行還沒確認撥款完成，錢實際上還沒動；跟 CreateRefundHandler
/// 同一個原則，分錄要等 <see cref="ConfirmPayoutRequest.ConfirmPayoutRequestHandler"/> 才記。
///
/// 可用餘額**當場查 Ledger 加總**（`merchant-payable` 的 Credit−Debit），不是鏡射欄位——

/// </summary>
public class CreatePayoutRequestHandler(
    IMerchantRepository merchantRepository,
    IPayoutReservationRepository reservationRepository,
    IPayoutRequestRepository payoutRequestRepository,
    ILedgerRepository ledgerRepository,
    IdempotencyGuard idempotency,
    IPayoutGate payoutGate,
    IUnitOfWork unitOfWork) : IRequestHandler<CreatePayoutRequestCommand, CreatePayoutRequestResult>
{
    /// <summary>跟 CreateRefundHandler 同一個理由：CAS 衝突不一定是「有人也在申請撥款」，
    /// 可能是不相干的欄位競態，值得重試而非直接回錯誤，但要設上限防病態無窮迴圈。</summary>
    private const int MaxAttempts = 3;

    public async Task<CreatePayoutRequestResult> Handle(CreatePayoutRequestCommand request, CancellationToken cancellationToken)
    {
        Merchant? merchant = merchantRepository.GetByPublicId(request.MerchantPublicId);
        if (merchant is null)
        {
            return new CreatePayoutRequestResult(false, null, "Merchant not found");
        }

        var scope = new IdempotencyScope(merchant.Id, IdempotencyOperations.Payout, request.IdempotencyKey);
        CreatePayoutRequestResult? replay = idempotency.CheckOrStart<CreatePayoutRequestResult>(scope, request);
        if (replay is not null)
        {
            return replay;
        }

        // 全域撥款開關（design/08-launch-fear-list.md §7）：DB 還原後預設關閉，對齊銀行對帳單前不收新撥款。
        // 放在冪等檢查之後：回應照樣存進冪等紀錄，同一把 key 重送會拿到同一個答案。
        if (!payoutGate.IsOpen)
        {
            return await Finish(scope, new CreatePayoutRequestResult(false, null, $"Payouts are currently closed: {payoutGate.Description}"));
        }

        // 商家層級的關閉（守恆檢查發現這個商家的帳不對，design/08-conservation-checks.md）。
        // 只擋「申請新撥款」；已送出的 Pending 撥款仍可確認結果。
        if (merchant.PayoutsBlocked)
        {
            return await Finish(scope, new CreatePayoutRequestResult(false, null, $"Payouts are blocked for this merchant: {merchant.PayoutsBlockedReason}"));
        }

        if (request.AmountMinorUnit <= 0 || request.Currency is not ("TWD" or "USD" or "JPY"))
            return await Finish(scope, new CreatePayoutRequestResult(false, null, "Invalid amount or currency"));
        var amount = new Money(request.AmountMinorUnit, request.Currency);

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            PayoutReservation reservation = await reservationRepository.GetOrCreateAsync(merchant.Id, amount.Currency);

            long netMinorUnit = await ledgerRepository.GetAccountBalanceAsync("merchant-payable", amount.Currency, merchant.Id);
            var available = new Money(netMinorUnit, amount.Currency);

            if (!reservation.TryReserve(amount, available))
            {
                return await Finish(scope, new CreatePayoutRequestResult(
                    false, null, $"Cannot payout {amount}: available={available}, already reserved={reservation.Reserved}"));
            }

            reservationRepository.Save(reservation);

            var payoutRequest = new PayoutRequest(merchant.Id, amount);
            payoutRequestRepository.Add(payoutRequest);

            try
            {
                return await Finish(scope, new CreatePayoutRequestResult(true, payoutRequest.PublicId, null));
            }
            catch (DbUpdateConcurrencyException)
            {
                // 這次的異動（Reservation 佔用 ＋ 新的 PayoutRequest）整批沒有真的寫進去，
                // 撤銷 PayoutRequest 避免下一次 SaveChanges 重複嘗試插入，重讀 Reservation
                // 現在的真實狀態再重試——跟 CreateRefundHandler 同一套模式。
                payoutRequestRepository.Discard(payoutRequest);
                await reservationRepository.ReloadAsync(reservation);
                continue;
            }
        }

        return await Finish(scope, new CreatePayoutRequestResult(false, null, "Too many concurrent update conflicts, please retry"));
    }

    private async Task<CreatePayoutRequestResult> Finish(IdempotencyScope scope, CreatePayoutRequestResult result)
    {
        idempotency.Complete(scope, result);
        await unitOfWork.SaveChangesAsync();
        return result;
    }
}
