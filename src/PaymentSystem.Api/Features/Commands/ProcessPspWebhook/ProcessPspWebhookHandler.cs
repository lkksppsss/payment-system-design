using System.Text.Json;

using MediatR;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Notifications;
using PaymentSystem.Domain.Outbox;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.ProcessPspWebhook;

/// <summary>
/// 通用 PSP webhook 的驗簽＋去重＋分派（design/02-payment-state-machine.md §3，2026-09-17補——
/// 這個契約 2026-08-25 定案後從沒真的落地過，`RefundsController.Complete`／`DisputesController`
/// 的確認端點一路都是「手動觸發版本」）。
///
/// **這裡驗簽而不是在 Controller**：跟這個系統其餘 use case 同一個原則——F12 跳進一個 handler
/// 就看得到這個 use case 會發生的全部事情（見 CapturePaymentHandler 的說明），驗簽也是這個
/// use case 的一部分，不該散在 Controller 裡。
///
/// 佔位獨立提交。每次嘗試將付款變更、通知、Outbox 與事件完成標記一起提交。
/// 只有付款的 RowVersion 衝突才重讀並重新判斷事件，避免把暫時性失敗記成已完成。
/// </summary>
public class ProcessPspWebhookHandler(
    IPaymentRepository paymentRepository,
    IWebhookSignatureVerifier signatureVerifier,
    IdempotencyGuard idempotency,
    IMerchantNotificationRepository notificationRepository,
    IOutboxRepository outboxRepository,
    IActorContext actorContext,
    IUnitOfWork unitOfWork) : IRequestHandler<ProcessPspWebhookCommand, ProcessPspWebhookResult>
{
    private const int MaxAttempts = 3;

    public async Task<ProcessPspWebhookResult> Handle(ProcessPspWebhookCommand request, CancellationToken cancellationToken)
    {
        if (!signatureVerifier.Verify(request.RawBody, request.Signature))
        {
            return new ProcessPspWebhookResult(false, StatusCodes.Status401Unauthorized, "Invalid signature");
        }

        PspWebhookEvent? webhookEvent = request.ParsedEvent;
        if (webhookEvent is null || !IdempotencyScope.IsValidKey(webhookEvent.EventId) ||
            webhookEvent.EventId.Length > 100 || webhookEvent.Reason?.Length > 496)
        {
            return new ProcessPspWebhookResult(false, StatusCodes.Status400BadRequest, "Invalid payload");
        }

        // 驗簽通過才知道這是 PSP 的事件，操作者在這裡設定（design/08-audit-trail.md）：後面的狀態變更都記在這個 event ID 底下。
        actorContext.Set(Actor.PspWebhook(webhookEvent.EventId));

        // 去重：event ID 沿用 ADR-003 的 request log 機制（design/02-payment-state-machine.md §3）。
        var payment = paymentRepository.GetByPublicId(webhookEvent.PaymentId);
        if (payment is null)
            return webhookEvent.EventType is "payment.aml_frozen" or "payment.aml_cleared"
                ? new ProcessPspWebhookResult(false, StatusCodes.Status400BadRequest, "Payment not found")
                : new ProcessPspWebhookResult(true, StatusCodes.Status200OK, "Unhandled event type");

        var scope = new IdempotencyScope(payment.MerchantId, IdempotencyOperations.PspWebhook, webhookEvent.EventId);
        ProcessPspWebhookResult? replay = idempotency.CheckOrStart<ProcessPspWebhookResult>(scope, webhookEvent);
        if (replay is not null)
        {
            return replay;
        }

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessPspWebhookResult result = webhookEvent.EventType switch
            {
                "payment.aml_frozen" => await ApplyHold(payment, true, $"AML:{webhookEvent.Reason ?? "unspecified"}"),
                "payment.aml_cleared" => await ApplyHold(payment, false, "AML cleared"),
                _ => new ProcessPspWebhookResult(true, StatusCodes.Status200OK, $"Unhandled event type: {webhookEvent.EventType}"),
            };

            idempotency.Complete(scope, result);
            try
            {
                await unitOfWork.SaveChangesAsync();
                return result;
            }
            catch (DbUpdateConcurrencyException ex) when (
                ex.Entries.Count == 1 && ReferenceEquals(ex.Entries[0].Entity, payment))
            {
                // 本輪交易已回滾。重新判斷付款是否已過期，並重算尚未提交的回應。
                if (attempt == MaxAttempts) break;
                await paymentRepository.ReloadAsync(payment);
            }
        }

        // 結束本次請求並丟棄 DbContext。DB 僅留下 InProgress，沿用既有逾時回收機制。
        return new ProcessPspWebhookResult(false, StatusCodes.Status409Conflict, "Too many concurrent update conflicts, please retry");
    }

    private async Task<ProcessPspWebhookResult> ApplyHold(Payment payment, bool hold, string reason)
    {
        // 凍結中的授權已被過期批次取消（<see cref="Payment.TryExpire"/> 刻意保留 IsOnHold），AML 才來解凍：
        // 狀態不動（終態），改成通知商家重新授權（design/07-authorization-expiry-scale.md §6）。
        // 回 200 讓 PSP 停止重送；直接落到 SetOnHold 會被終態擋下回 400，事件既沒記錄、商家也不知情。
        // 只有「系統過期」才會留下 Voided＋IsOnHold 的組合——主動 void 在凍結中被擋，凍結事件也打不進 Voided。
        if (!hold && payment.Status == PaymentStatus.Voided && payment.IsOnHold)
        {
            if (!await notificationRepository.ExistsAsync(payment.Id, MerchantNotificationType.ReauthorizationRequired))
            {
                notificationRepository.Add(MerchantNotification.ReauthorizationRequired(payment.MerchantId, payment.Id));

                // 同一個交易再寫一筆 Outbox 事件，之後由搬運程序送給商家；MerchantNotification 是「該通知」的業務紀錄，
                // Outbox 是送達機制，兩者分開——送達失敗、重送、進死信都只動 Outbox，不動業務紀錄。
                outboxRepository.Add(OutboxMessage.Create(payment.MerchantId, "payment.reauthorization_required", JsonSerializer.Serialize(new
                {
                    paymentId = payment.PublicId,
                    reason = "授權已過期被取消，AML 解凍時付款已是終態；請要求客戶重新授權",
                })));
            }

            return new ProcessPspWebhookResult(true, StatusCodes.Status200OK, "Payment already voided; merchant notified to re-authorize");
        }

        if (!payment.SetOnHold(hold, reason))
        {
            return new ProcessPspWebhookResult(
                false, StatusCodes.Status400BadRequest, $"Cannot set hold={hold} on payment {payment.PublicId} from status {payment.Status}");
        }

        paymentRepository.Save(payment);
        return new ProcessPspWebhookResult(true, StatusCodes.Status200OK, null);
    }
}
