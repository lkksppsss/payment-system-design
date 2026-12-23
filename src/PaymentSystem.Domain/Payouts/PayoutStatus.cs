namespace PaymentSystem.Domain.Payouts;

/// <summary>撥款請求狀態機。定義見 design/07-merchant-payout.md §3。</summary>
public enum PayoutStatus
{
    Pending,
    Succeeded,
    Failed,
}
