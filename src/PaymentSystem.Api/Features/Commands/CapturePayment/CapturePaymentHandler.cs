using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Outbox;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.CapturePayment;

/// <summary>
/// 請款。一個 API 一個 handler，這個 use case 會發生的事全部寫在這裡，由上往下讀完就是全貌。
/// </summary>
public class CapturePaymentHandler(
    IPaymentRepository paymentRepository,
    ILedgerRepository ledgerRepository,
    IOutboxRepository outboxRepository,
    IdempotencyGuard idempotency,
    IUnitOfWork unitOfWork) : IRequestHandler<CapturePaymentCommand, CapturePaymentResult>
{
    /// <summary>
    /// 樂觀並發衝突不代表「這次一定不能 capture」——可能只是撞上一個不相干的欄位競態
    /// （見並行案例：`SetOnHold(false)` 跟 capture 同時發生，RowVersion 照樣跳號，
    /// 但重讀後 payment 其實還是完全可以 capture）。這種情況要重試，不是直接回錯誤；
    /// 上限只是防止病態情況無窮重試。
    /// </summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// PSP 處理成本估計費率（2026-09-18 決策：跟 <see cref="Payment.FeeAmountMinorUnit"/> 同一個
    /// 時間點——Capture 當下用固定費率估，不是等對帳報表才記）。**示意值，不是真實 PSP 合約費率**
    /// ——這系統沒有真實 PSP 可接，真的接上後要回頭用合約費率／報表校正，屬可逆成本低的假設
    /// （跟 <c>ReconciliationJob</c> 08:00 假設值同一類）。跟 <c>platform-fee-revenue</c>（我方跟
    /// 商家收的錢）分開記，見 design/06-reconciliation.md §2。
    /// </summary>
    private const int PspCostBasisPoints = 250; // 2.5%，僅示意

    public async Task<CapturePaymentResult> Handle(CapturePaymentCommand request, CancellationToken cancellationToken)
    {
        Payment? payment = paymentRepository.GetByPublicId(request.PaymentPublicId);
        if (payment is null)
        {
            return new CapturePaymentResult(false, "Payment not found");
        }

        var scope = new IdempotencyScope(payment.MerchantId, IdempotencyOperations.Capture, request.IdempotencyKey);
        CapturePaymentResult? replay = idempotency.CheckOrStart<CapturePaymentResult>(scope, request);
        if (replay is not null)
        {
            return replay;
        }

        // 冪等第二層（正式）。第一層是 Controller 上的 [Idempotent]（Redis 擋並發）。
        // 回傳非 null 代表這個 key 上次已經做完了——直接回原結果，不重做。

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (!payment.TryTransitionTo(PaymentStatus.Captured))
            {
                return await Finish(scope, new CapturePaymentResult(false, $"Cannot capture from status {payment.Status}"));
            }

            paymentRepository.Save(payment);

            var entries = new List<LedgerEntry> {
                LedgerEntry.Debit("psp-clearing-account", payment.Amount, payment.Id)
            };
            if (payment.FeeAmountMinorUnit < 0 || payment.FeeAmountMinorUnit > payment.AmountMinorUnit)
                throw new InvalidOperationException("Invalid stored payment fee");
            if (payment.MerchantNet.IsPositive)
                entries.Add(LedgerEntry.Credit("merchant-payable", payment.MerchantNet, payment.Id, payment.MerchantId));
            if (payment.Fee.IsPositive)
                entries.Add(LedgerEntry.Credit("platform-fee-revenue", payment.Fee, payment.Id));

            // PSP 處理成本（2026-09-18）：從 psp-clearing-account 這筆已入帳的毛額裡認列 PSP 的抽成，
            // 反映「這筆錢有一部分從沒真的可動用」——跟 platform-fee-revenue 是兩筆獨立事實，
            // 不能因為訂價公式把兩者相加，就也把帳本記錄併在一起（見 design/06-reconciliation.md）。
            var pspCost = new Money((long)((decimal)payment.AmountMinorUnit * PspCostBasisPoints / 10000), payment.Currency);
            if (pspCost.IsPositive)
            {
                entries.Add(LedgerEntry.Debit("psp-processing-cost", pspCost, payment.Id));
                entries.Add(LedgerEntry.Credit("psp-clearing-account", pspCost, payment.Id));
            }

            var transaction = LedgerTransaction.Create("Payment", payment.Id, entries);
            ledgerRepository.Add(transaction);

            // 通知商家「這筆付款已請款」：事件與狀態、分錄同一個交易寫入（Outbox），之後由搬運程序送出，
            // 商家端點壞了也不會丟；送達與重送見 DeliverOutboxHandler。
            var capturedEvent = OutboxMessage.Create(payment.MerchantId, "payment.captured", JsonSerializer.Serialize(new
            {
                paymentId = payment.PublicId,
                amountMinorUnit = payment.AmountMinorUnit,
                merchantNetMinorUnit = payment.MerchantNet.MinorUnit,
                currency = payment.Currency,
            }));
            outboxRepository.Add(capturedEvent);

            try
            {
                return await Finish(scope, new CapturePaymentResult(true, null));
            }
            catch (DbUpdateConcurrencyException)
            {
                // 另一個並發寫入（不一定是別人也在 capture，可能是 SetOnHold 這類不相干的欄位變動）
                // 讓上面那次 SaveChanges 整個失敗，沒有一筆真的寫進資料庫。兩件事要做：
                // 1) 把這次沒能寫進去的 ledger transaction 從 change tracker 撤銷，否則下一次
                //    SaveChanges 還是會嘗試插入它；2) 重讀 payment 現在的真實狀態再決定——
                //    見 design/04-concurrent-capture-protection.md 失敗模式表。
                ledgerRepository.Discard(transaction);
                outboxRepository.Discard(capturedEvent);
                await paymentRepository.ReloadAsync(payment);

                switch (payment.Status)
                {
                    case PaymentStatus.Captured:
                        // 贏家已經幫你達成了要的結果，effectively-once：不重做，直接回成功。
                        return await Finish(scope, new CapturePaymentResult(true, null));

                    case PaymentStatus.Authorized when payment.IsOnHold:
                        return await Finish(scope, new CapturePaymentResult(false, "Payment is on hold, cannot capture"));

                    case PaymentStatus.Authorized:
                        // 狀態仍然可以 capture——衝突是不相干的欄位競態，重試本輪迴圈。
                        continue;

                    default:
                        return await Finish(scope, new CapturePaymentResult(false, $"Cannot capture from status {payment.Status}"));
                }
            }
        }

        return await Finish(scope, new CapturePaymentResult(false, "Too many concurrent update conflicts, please retry"));
    }

    /// <summary>
    /// 記下結果供未來重播，然後一次提交——payment 狀態、ledger 分錄、冪等標記同生共死。
    /// 失敗的結果也要記：商家用同一個 key 重送時該拿到同樣的失敗，而不是重跑一次。
    /// </summary>
    private async Task<CapturePaymentResult> Finish(IdempotencyScope scope, CapturePaymentResult result)
    {
        idempotency.Complete(scope, result);
        await unitOfWork.SaveChangesAsync();
        return result;
    }
}
