using PaymentSystem.Domain.CrossBorder;
using PaymentSystem.Domain.Disputes;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Payouts;
using PaymentSystem.Domain.Refunds;
using PaymentSystem.Domain.Reserves;

namespace PaymentSystem.Domain.Auditing;

/// <summary>
/// 「每種轉換有固定原因碼」的對照（design/08-audit-trail.md）。純函式，可單獨測試。
/// 同一個轉換有多種可能原因時（例：<c>Authorized→Voided</c> 可能是商家取消或過期），
/// 這裡給預設值，呼叫端用 <see cref="IActorContext.ReasonOverride"/> 蓋過。
/// </summary>
public static class AuditReasonMapper
{
    public static AuditReasonCode ForPayment(PaymentStatus? from, PaymentStatus to) => to switch
    {
        PaymentStatus.Authorized => AuditReasonCode.PaymentAuthorized,
        PaymentStatus.Captured => AuditReasonCode.PaymentCaptured,
        PaymentStatus.Voided => AuditReasonCode.PaymentVoidedByRequest,
        PaymentStatus.Failed => AuditReasonCode.PaymentFailed,
        _ => AuditReasonCode.StatusChanged,
    };

    /// <summary>AML 凍結／解除不改 <c>Status</c>，只改 <c>IsOnHold</c> 旗標，所以另外記一列。</summary>
    public static AuditReasonCode ForHold(bool onHold) => onHold ? AuditReasonCode.AmlFrozen : AuditReasonCode.AmlCleared;

    public static AuditReasonCode ForMerchantPayoutGate(bool blocked) =>
        blocked ? AuditReasonCode.PayoutsBlockedByConservationCheck : AuditReasonCode.PayoutsReopened;

    public static AuditReasonCode ForRefund(RefundStatus? from, RefundStatus to) => (from, to) switch
    {
        (null, RefundStatus.Pending) => AuditReasonCode.RefundRequested,
        (_, RefundStatus.Succeeded) => AuditReasonCode.RefundSucceeded,
        (_, RefundStatus.Failed) => AuditReasonCode.RefundFailed,
        _ => AuditReasonCode.StatusChanged,
    };

    public static AuditReasonCode ForDispute(DisputeStatus? from, DisputeStatus to) => (from, to) switch
    {
        (null, DisputeStatus.Pending) => AuditReasonCode.DisputeOpened,
        (_, DisputeStatus.Won) => AuditReasonCode.DisputeWon,
        (_, DisputeStatus.Lost) => AuditReasonCode.DisputeLost,
        _ => AuditReasonCode.StatusChanged,
    };

    public static AuditReasonCode ForPayout(PayoutStatus? from, PayoutStatus to) => (from, to) switch
    {
        (null, PayoutStatus.Pending) => AuditReasonCode.PayoutRequested,
        (_, PayoutStatus.Succeeded) => AuditReasonCode.PayoutSucceeded,
        (_, PayoutStatus.Failed) => AuditReasonCode.PayoutFailed,
        _ => AuditReasonCode.StatusChanged,
    };

    public static AuditReasonCode ForReserveHold(ReserveHoldStatus? from, ReserveHoldStatus to) => (from, to) switch
    {
        (null, ReserveHoldStatus.Held) => AuditReasonCode.ReserveHeld,
        (_, ReserveHoldStatus.Released) => AuditReasonCode.ReserveReleased,
        _ => AuditReasonCode.StatusChanged,
    };

    /// <summary>
    /// 同樣回到 <c>FundsReceived</c> 有三種來源（入帳／退匯／未知確認沒送出／法遵放行），所以要看 from 才分得出原因。
    /// </summary>
    public static AuditReasonCode ForCrossBorder(CrossBorderTransferStatus? from, CrossBorderTransferStatus to) => (from, to) switch
    {
        (null, CrossBorderTransferStatus.Quoted) => AuditReasonCode.CrossBorderQuoted,
        (_, CrossBorderTransferStatus.AwaitingTopUp) => AuditReasonCode.CrossBorderAwaitingTopUp,
        (CrossBorderTransferStatus.InTransit, CrossBorderTransferStatus.FundsReceived) => AuditReasonCode.CrossBorderReturnedFromBank,
        (CrossBorderTransferStatus.OutcomeUnknown, CrossBorderTransferStatus.FundsReceived) => AuditReasonCode.CrossBorderUnknownResolvedNotSent,
        (CrossBorderTransferStatus.ComplianceHold, CrossBorderTransferStatus.FundsReceived) => AuditReasonCode.CrossBorderComplianceReleased,
        (_, CrossBorderTransferStatus.FundsReceived) => AuditReasonCode.CrossBorderFundsReceived,
        (_, CrossBorderTransferStatus.InTransit) => AuditReasonCode.CrossBorderDispatched,
        (_, CrossBorderTransferStatus.OutcomeUnknown) => AuditReasonCode.CrossBorderOutcomeUnknown,
        (_, CrossBorderTransferStatus.Delivered) => AuditReasonCode.CrossBorderDelivered,
        (_, CrossBorderTransferStatus.ComplianceHold) => AuditReasonCode.CrossBorderComplianceHold,
        (_, CrossBorderTransferStatus.RefundPending) => AuditReasonCode.CrossBorderRefundRequested,
        (_, CrossBorderTransferStatus.Refunded) => AuditReasonCode.CrossBorderRefunded,
        _ => AuditReasonCode.StatusChanged,
    };
}
