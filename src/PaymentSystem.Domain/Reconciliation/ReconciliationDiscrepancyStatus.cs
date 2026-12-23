namespace PaymentSystem.Domain.Reconciliation;

/// <summary>人工覆核佇列裡一筆差異的處理狀態。</summary>
public enum ReconciliationDiscrepancyStatus
{
    Open,
    Resolved,
}
