using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.CrossBorder;
using PaymentSystem.Domain.Disputes;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Payouts;
using PaymentSystem.Domain.Refunds;
using PaymentSystem.Domain.Reserves;

namespace PaymentSystem.Tests.Domain.Auditing;

public class ActorTests
{
    [Fact]
    public void 維運操作沒填說明直接丟例外()
    {
        Assert.Throws<ArgumentException>(() => new Actor(ActorType.Operator, "ops-1"));
        Assert.Throws<ArgumentException>(() => new Actor(ActorType.Operator, "ops-1", "   "));
    }

    [Fact]
    public void 維運操作有說明可以建立()
    {
        var actor = new Actor(ActorType.Operator, "ops-1", "客服單 #123 確認後手動重放");

        Assert.Equal("客服單 #123 確認後手動重放", actor.Note);
    }

    [Fact]
    public void 其他類型不強制說明()
    {
        Assert.Null(new Actor(ActorType.Merchant, "m-1").Note);
        Assert.Null(Actor.Job("AuthorizationExpiryJob").Note);
        Assert.Null(Actor.PspWebhook("evt-1").Note);
    }

    [Fact]
    public void ActorId不可為空()
    {
        Assert.Throws<ArgumentException>(() => new Actor(ActorType.Merchant, " "));
    }

    [Fact]
    public void 入口漏設操作者時讀取Current直接丟例外_不悄悄回unknown()
    {
        var context = new ActorContext();

        Assert.False(context.IsSet);
        Assert.Throws<ActorNotSetException>(() => context.Current);
    }

    [Fact]
    public void 設定後可以讀到()
    {
        var context = new ActorContext();
        context.Set(Actor.Job("ReconciliationJob"));

        Assert.True(context.IsSet);
        Assert.Equal("ReconciliationJob", context.Current.Id);
    }
}

public class AuditReasonMapperTests
{
    [Fact]
    public void Payment的主要轉換各有固定原因碼()
    {
        Assert.Equal(AuditReasonCode.PaymentAuthorized, AuditReasonMapper.ForPayment(null, PaymentStatus.Authorized));
        Assert.Equal(AuditReasonCode.PaymentCaptured, AuditReasonMapper.ForPayment(PaymentStatus.Authorized, PaymentStatus.Captured));
        Assert.Equal(AuditReasonCode.PaymentVoidedByRequest, AuditReasonMapper.ForPayment(PaymentStatus.Authorized, PaymentStatus.Voided));
        Assert.Equal(AuditReasonCode.PaymentFailed, AuditReasonMapper.ForPayment(PaymentStatus.Created, PaymentStatus.Failed));
    }

    [Fact]
    public void AML凍結與解除是同一個旗標的兩個方向()
    {
        Assert.Equal(AuditReasonCode.AmlFrozen, AuditReasonMapper.ForHold(true));
        Assert.Equal(AuditReasonCode.AmlCleared, AuditReasonMapper.ForHold(false));
    }

    [Fact]
    public void 退款爭議撥款準備金的轉換各有原因碼()
    {
        Assert.Equal(AuditReasonCode.RefundRequested, AuditReasonMapper.ForRefund(null, RefundStatus.Pending));
        Assert.Equal(AuditReasonCode.RefundSucceeded, AuditReasonMapper.ForRefund(RefundStatus.Pending, RefundStatus.Succeeded));
        Assert.Equal(AuditReasonCode.RefundFailed, AuditReasonMapper.ForRefund(RefundStatus.Pending, RefundStatus.Failed));

        Assert.Equal(AuditReasonCode.DisputeOpened, AuditReasonMapper.ForDispute(null, DisputeStatus.Pending));
        Assert.Equal(AuditReasonCode.DisputeWon, AuditReasonMapper.ForDispute(DisputeStatus.Pending, DisputeStatus.Won));
        Assert.Equal(AuditReasonCode.DisputeLost, AuditReasonMapper.ForDispute(DisputeStatus.Pending, DisputeStatus.Lost));

        Assert.Equal(AuditReasonCode.PayoutRequested, AuditReasonMapper.ForPayout(null, PayoutStatus.Pending));
        Assert.Equal(AuditReasonCode.PayoutSucceeded, AuditReasonMapper.ForPayout(PayoutStatus.Pending, PayoutStatus.Succeeded));
        Assert.Equal(AuditReasonCode.PayoutFailed, AuditReasonMapper.ForPayout(PayoutStatus.Pending, PayoutStatus.Failed));

        Assert.Equal(AuditReasonCode.ReserveHeld, AuditReasonMapper.ForReserveHold(null, ReserveHoldStatus.Held));
        Assert.Equal(AuditReasonCode.ReserveReleased, AuditReasonMapper.ForReserveHold(ReserveHoldStatus.Held, ReserveHoldStatus.Released));
    }

    [Fact]
    public void 跨境出款的每個狀態有原因碼_且回到FundsReceived能依來源區分()
    {
        var s = CrossBorderTransferStatus.Quoted;
        Assert.Equal(AuditReasonCode.CrossBorderQuoted, AuditReasonMapper.ForCrossBorder(null, CrossBorderTransferStatus.Quoted));
        Assert.Equal(AuditReasonCode.CrossBorderFundsReceived, AuditReasonMapper.ForCrossBorder(s, CrossBorderTransferStatus.FundsReceived));
        Assert.Equal(AuditReasonCode.CrossBorderFundsReceived, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.AwaitingTopUp, CrossBorderTransferStatus.FundsReceived));
        Assert.Equal(AuditReasonCode.CrossBorderAwaitingTopUp, AuditReasonMapper.ForCrossBorder(s, CrossBorderTransferStatus.AwaitingTopUp));
        Assert.Equal(AuditReasonCode.CrossBorderDispatched, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.FundsReceived, CrossBorderTransferStatus.InTransit));
        Assert.Equal(AuditReasonCode.CrossBorderOutcomeUnknown, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.FundsReceived, CrossBorderTransferStatus.OutcomeUnknown));
        Assert.Equal(AuditReasonCode.CrossBorderDelivered, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.InTransit, CrossBorderTransferStatus.Delivered));
        Assert.Equal(AuditReasonCode.CrossBorderComplianceHold, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.FundsReceived, CrossBorderTransferStatus.ComplianceHold));
        Assert.Equal(AuditReasonCode.CrossBorderRefundRequested, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.ComplianceHold, CrossBorderTransferStatus.RefundPending));
        Assert.Equal(AuditReasonCode.CrossBorderRefunded, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.RefundPending, CrossBorderTransferStatus.Refunded));

        // 同樣「回到 FundsReceived」，三種來源是三種不同的事。
        Assert.Equal(AuditReasonCode.CrossBorderReturnedFromBank, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.InTransit, CrossBorderTransferStatus.FundsReceived));
        Assert.Equal(AuditReasonCode.CrossBorderUnknownResolvedNotSent, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.OutcomeUnknown, CrossBorderTransferStatus.FundsReceived));
        Assert.Equal(AuditReasonCode.CrossBorderComplianceReleased, AuditReasonMapper.ForCrossBorder(CrossBorderTransferStatus.ComplianceHold, CrossBorderTransferStatus.FundsReceived));
    }

    [Fact]
    public void 沒有對照的轉換落到StatusChanged_讓遺漏看得見()
    {
        Assert.Equal(AuditReasonCode.StatusChanged, AuditReasonMapper.ForRefund(RefundStatus.Succeeded, RefundStatus.Pending));
    }
}
