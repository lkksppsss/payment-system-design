namespace PaymentSystem.Domain.Refunds;

/// <summary>退款狀態機。定義見 design/05-refund.md。</summary>
public enum RefundStatus
{
    Pending,
    Succeeded,
    Failed,
}
