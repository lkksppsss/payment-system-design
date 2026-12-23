namespace PaymentSystem.Domain.Reconciliation;

/// <summary>
/// 對帳差異的三種分類（design/06-reconciliation.md）。
/// </summary>
public enum DiscrepancyType
{
    /// <summary>我方顯示 Captured，PSP 報表沒有——先走主動查詢＋確認機制，仍缺口才會走到這裡。</summary>
    LocalOnly,

    /// <summary>PSP 報表有這筆，我方找不到對應的 Captured 付款。</summary>
    RemoteOnly,

    /// <summary>兩邊都有，金額對不上。</summary>
    AmountMismatch,
}
