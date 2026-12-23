using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.ExpireAuthorizations;

/// <summary>
/// 排程主邏輯（2026-09-18，design/01-funds-flow.md 提過的「未 capture 授權過期」規則第一次落地）。
/// **不是即時路徑的一部分**——由 <c>PaymentSystem.Api/Jobs/AuthorizationExpiryJob.cs</c> 排程觸發，
/// 跟 <c>RunReconciliationHandler</c> 同一種分工。
/// 2026-10-21（design/07-authorization-expiry-scale.md）：改成**游標分頁**一批一批處理，不再一次載入全部候選；
/// 凍結中（<c>IsOnHold</c>）的過期授權也一併取消（決策 B，翻 9/18「凍結中跳過」）。
/// </summary>
public class ExpireAuthorizationsHandler(
    IPaymentRepository paymentRepository,
    IUnitOfWork unitOfWork,
    IClock clock,
    IActorContext actorContext) : IRequestHandler<ExpireAuthorizationsCommand, ExpireAuthorizationsResult>
{
    /// <summary>2026-09-18 決策：抓 6 天（業界常見 5–7 天），這系統自己排程判斷過期、不等 PSP 主動通知。</summary>
    private const int ExpiryDays = 6;

    private const int MaxAttempts = 3;

    /// <summary>每批取幾筆（2026-10-21，設計卡取 500）。測試可覆寫成小值驗證多批與游標。</summary>
    public int BatchSize { get; init; } = 500;

    public async Task<ExpireAuthorizationsResult> Handle(ExpireAuthorizationsCommand request, CancellationToken cancellationToken)
    {
        // 這支 handler 造成的 Authorized→Voided 一律是「系統過期」，不是商家主動取消（稽核原因碼，design/08-audit-trail.md）。
        actorContext.ReasonOverride = AuditReasonCode.AuthorizationExpired;

        DateTimeOffset cutoff = clock.UtcNow.AddDays(-ExpiryDays);

        int voided = 0, skipped = 0;
        AuthorizedCursor? cursor = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<Payment> batch = await paymentRepository.GetAuthorizedBeforeAsync(cutoff, BatchSize, cursor);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (Payment payment in batch)
            {
                for (int attempt = 1; attempt <= MaxAttempts; attempt++)
                {
                    if (!payment.TryExpire())
                    {
                        // 重讀後狀態已被別的路徑改走（例如 capture 搶贏、或另一輪已 void）——不再處理。
                        skipped++;
                        break;
                    }

                    paymentRepository.Save(payment);

                    try
                    {
                        await unitOfWork.SaveChangesAsync();
                        voided++;
                        break;
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        // 逐筆提交（不是整批一次 SaveChanges）——這一筆的衝突不該拖垮同一批次
                        // 其他已經處理成功的付款。重讀後如果狀態變了，下一輪迴圈用新狀態重新判斷。
                        await paymentRepository.ReloadAsync(payment);

                        if (attempt == MaxAttempts)
                        {
                            skipped++;
                        }
                    }
                }
            }

            // 游標一律往前推：不依賴「處理完會離開候選集」，衝突超限而仍留在候選集的筆
            // 也不會被下一批重複撈到，保證迴圈一定前進並結束。
            Payment last = batch[^1];
            cursor = new AuthorizedCursor(last.AuthorizedAt!.Value, last.Id);
        }

        return new ExpireAuthorizationsResult(voided, skipped);
    }
}
