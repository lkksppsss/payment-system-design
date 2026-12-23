using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.CrossBorder;
using PaymentSystem.Domain.Disputes;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Payouts;
using PaymentSystem.Domain.Refunds;
using PaymentSystem.Domain.Reserves;

namespace PaymentSystem.Infrastructure.Persistence;

/// <summary>
/// 掃描 change tracker，找出這一次 SaveChanges 會造成的狀態變更，產生對應的歷史列
/// （design/08-audit-trail.md）。**必須在實體真正存檔之前呼叫**——存檔後原始值就被重設，看不出變了什麼。
/// 新增的實體 Id 要等 IDENTITY 產生，所以回傳的是「延後建立」的工廠，存檔後才讀 <c>entity.Id</c>。
/// </summary>
internal static class StatusHistoryRecorder
{
    public static List<Func<StatusHistory>> Collect(ChangeTracker tracker, IActorContext actorContext, DateTimeOffset now)
    {
        var pending = new List<Func<StatusHistory>>();

        // 在這裡先不取 actorContext.Current：只有真的有歷史要寫才要求操作者，
        // 只動冪等紀錄、對帳進度這類不受稽核的存檔不需要它。
        Actor? actor = null;
        Actor RequireActor() => actor ??= actorContext.Current;

        foreach (EntityEntry entry in tracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            bool added = entry.State == EntityState.Added;

            switch (entry.Entity)
            {
                case Payment payment:
                    {
                        PaymentStatus? from = added ? null : Original<PaymentStatus>(entry, nameof(Payment.Status));
                        if (added || from != payment.Status)
                        {
                            Actor a = RequireActor();
                            PaymentStatus to = payment.Status;
                            string? fromText = from?.ToString();
                            AuditReasonCode reason = actorContext.ReasonOverride ?? AuditReasonMapper.ForPayment(from, to);
                            pending.Add(() => new PaymentHistory(payment.Id, fromText, to.ToString(), a, reason, null, actorContext.CorrelationId, now));
                        }

                        // AML 凍結／解除只改 IsOnHold、不改 Status，另記一列（from=to=當下狀態），原因放 Note——
                        // 這也補上 HoldReason 單欄位會被下一次覆蓋掉的缺口。
                        if (!added && Original<bool>(entry, nameof(Payment.IsOnHold)) != payment.IsOnHold)
                        {
                            Actor a = RequireActor();
                            string status = payment.Status.ToString();
                            AuditReasonCode reason = AuditReasonMapper.ForHold(payment.IsOnHold);
                            string? note = payment.HoldReason;
                            pending.Add(() => new PaymentHistory(payment.Id, status, status, a, reason, note, actorContext.CorrelationId, now));
                        }

                        break;
                    }

                case Merchant merchant when !added && Original<bool>(entry, nameof(Merchant.PayoutsBlocked)) != merchant.PayoutsBlocked:
                    {
                        // 商家撥款開關：關閉時原因放 Note；重新開放時 Note 取自維運操作者的說明（Operator 必填）。
                        Actor a = RequireActor();
                        bool blocked = merchant.PayoutsBlocked;
                        string from = blocked ? MerchantHistory.Open : MerchantHistory.Blocked;
                        string to = blocked ? MerchantHistory.Blocked : MerchantHistory.Open;
                        AuditReasonCode reason = AuditReasonMapper.ForMerchantPayoutGate(blocked);
                        string? note = blocked ? merchant.PayoutsBlockedReason : null;
                        pending.Add(() => new MerchantHistory(merchant.Id, from, to, a, reason, note, actorContext.CorrelationId, now));
                        break;
                    }

                case PayoutRequest payout:
                    AddStatusChange(entry, added, payout.Status, nameof(PayoutRequest.Status), RequireActor, actorContext, now, pending,
                        AuditReasonMapper.ForPayout,
                        (a, from, to, reason) => new PayoutHistory(payout.Id, from, to, a, reason, null, actorContext.CorrelationId, now));
                    break;

                case CrossBorderTransfer transfer:
                    AddStatusChange(entry, added, transfer.Status, nameof(CrossBorderTransfer.Status), RequireActor, actorContext, now, pending,
                        AuditReasonMapper.ForCrossBorder,
                        (a, from, to, reason) => new CrossBorderTransferHistory(
                            transfer.Id, from, to, a, reason,
                            // 合規凍結的原因放 Note（HoldReason 解除時會被清掉）。
                            transfer.Status == CrossBorderTransferStatus.ComplianceHold ? transfer.HoldReason : null,
                            actorContext.CorrelationId, now));
                    break;

                case Refund refund:
                    AddStatusChange(entry, added, refund.Status, nameof(Refund.Status), RequireActor, actorContext, now, pending,
                        AuditReasonMapper.ForRefund,
                        (a, from, to, reason) => new RefundHistory(refund.Id, from, to, a, reason, null, actorContext.CorrelationId, now));
                    break;

                case Dispute dispute:
                    AddStatusChange(entry, added, dispute.Status, nameof(Dispute.Status), RequireActor, actorContext, now, pending,
                        AuditReasonMapper.ForDispute,
                        (a, from, to, reason) => new DisputeHistory(dispute.Id, from, to, a, reason, null, actorContext.CorrelationId, now));
                    break;

                case ReserveHold hold:
                    AddStatusChange(entry, added, hold.Status, nameof(ReserveHold.Status), RequireActor, actorContext, now, pending,
                        AuditReasonMapper.ForReserveHold,
                        (a, from, to, reason) => new ReserveHoldHistory(hold.Id, from, to, a, reason, null, actorContext.CorrelationId, now));
                    break;
            }
        }

        return pending;
    }

    private static void AddStatusChange<TStatus>(
        EntityEntry entry,
        bool added,
        TStatus current,
        string statusProperty,
        Func<Actor> requireActor,
        IActorContext actorContext,
        DateTimeOffset now,
        List<Func<StatusHistory>> pending,
        Func<TStatus?, TStatus, AuditReasonCode> mapReason,
        Func<Actor, string?, string, AuditReasonCode, StatusHistory> create)
        where TStatus : struct, Enum
    {
        TStatus? from = added ? null : Original<TStatus>(entry, statusProperty);
        if (!added && EqualityComparer<TStatus>.Default.Equals(from!.Value, current))
        {
            return;
        }

        Actor actor = requireActor();
        string? fromText = from?.ToString();
        string toText = current.ToString();
        AuditReasonCode reason = actorContext.ReasonOverride ?? mapReason(from, current);
        pending.Add(() => create(actor, fromText, toText, reason));
    }

    private static T Original<T>(EntityEntry entry, string property) => (T)entry.Property(property).OriginalValue!;
}
