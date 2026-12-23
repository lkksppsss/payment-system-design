namespace PaymentSystem.Domain.Operations;

/// <summary>
/// 「狀態不會自己離開」的幾個地方的現況（design/08-stuck-detection-and-outbox-giveup.md §2）。
/// <c>*Total</c> 是目前處於該狀態的總筆數，<c>*Stuck</c> 是其中停留超過門檻的筆數——
/// 總筆數也要回報：每輪輸出若連續為 0，本身就可疑（查詢寫錯回 0 時心跳照樣更新）。
/// </summary>
public sealed record StuckStateCounts(
    int PendingRefundsTotal,
    int PendingRefundsStuck,
    int PendingPayoutsTotal,
    int PendingPayoutsStuck,
    int OpenDiscrepanciesTotal,
    int OpenDiscrepanciesOver24Hours,
    int OpenDiscrepanciesOver72Hours);
