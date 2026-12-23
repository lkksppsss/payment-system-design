namespace PaymentSystem.Domain.Reserves;

/// <summary>
/// 準備金扣留狀態機。只有兩態——定義見 design/05-reserve-negative-balance.md「為何這樣選」：
/// release 是純內部 DB 寫入、沒有外部依賴，不需要 Pending 中間態；也刻意不設「已扣」終態。
/// </summary>
public enum ReserveHoldStatus
{
    Held,
    Released,
}
