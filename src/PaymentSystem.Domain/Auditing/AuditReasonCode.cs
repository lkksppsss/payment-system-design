namespace PaymentSystem.Domain.Auditing;

/// <summary>
/// 狀態變更的原因碼（列舉，必填）——可統計（例：上月多少筆因 AML 凍結）。
/// 人工操作的自由說明放 <c>Note</c>，不放在這裡（design/08-audit-trail.md）。
/// </summary>
public enum AuditReasonCode
{
    // Payment
    PaymentAuthorized,
    PaymentCaptured,
    PaymentVoidedByRequest,
    AuthorizationExpired,
    PaymentFailed,
    AmlFrozen,
    AmlCleared,

    // Refund
    RefundRequested,
    RefundSucceeded,
    RefundFailed,

    // Dispute
    DisputeOpened,
    DisputeWon,
    DisputeLost,

    // Payout
    PayoutRequested,
    PayoutSucceeded,
    PayoutFailed,

    // ReserveHold
    ReserveHeld,
    ReserveReleased,

    // CrossBorderTransfer
    CrossBorderQuoted,
    CrossBorderFundsReceived,
    CrossBorderAwaitingTopUp,
    CrossBorderDispatched,
    CrossBorderOutcomeUnknown,
    CrossBorderUnknownResolvedNotSent,
    CrossBorderDelivered,
    CrossBorderReturnedFromBank,
    CrossBorderComplianceHold,
    CrossBorderComplianceReleased,
    CrossBorderRefundRequested,
    CrossBorderRefunded,

    // Merchant 撥款開關／全域撥款開關
    PayoutsBlockedByConservationCheck,
    PayoutsReopened,
    PayoutGateOpened,
    PayoutGateClosed,

    /// <summary>沒有對應的預設原因碼的轉換。出現這個值表示有新的狀態轉換還沒補原因碼對照。</summary>
    StatusChanged,
}
