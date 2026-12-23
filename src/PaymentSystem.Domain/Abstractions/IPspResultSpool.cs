namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// 一筆「PSP 已經回應、但還沒確定寫進資料庫」的授權結果（write-ahead 暫存）。
/// 欄位足以在資料庫恢復後重建 <c>Payment</c> 並補寫冪等紀錄，不需要再問 PSP 一次。
/// </summary>
public sealed record PspResultSpoolEntry(
    string IdempotencyKey,
    Guid MerchantPublicId,
    long AmountMinorUnit,
    string Currency,
    long FeeAmountMinorUnit,
    string PspTransactionId,
    bool Approved,
    string? DeclineReason,
    DateTimeOffset SpooledAt,
    string? Operation = null);

/// <summary>
/// PSP 結果的 write-ahead 暫存（design/08-launch-fear-list.md §3 第 1 發的修正）：
/// 收到 PSP 回應的**當下**先把結果存進**獨立於資料庫失效範圍**的持久暫存區，再寫資料庫。
/// 否則「PSP 已扣款成功、資料庫剛好掛了」時，成功的事實只存在 API 程序的記憶體裡，程序一重啟就消失。
///
/// 目前的實作是本機檔案（最笨版本）：脫離了資料庫的失效範圍，但**仍是單機**——主機整台壞掉或容器被替換
/// 就一起沒了；正式環境要換成真正獨立的持久佇列或共用儲存。
/// </summary>
public interface IPspResultSpool
{
    /// <summary>落地（必須真的寫到持久儲存才算數，不能只放在記憶體或作業系統快取）。同一範圍不可覆寫。</summary>
    void Append(PspResultSpoolEntry entry);

    PspResultSpoolEntry? Find(Guid merchantPublicId, string operation, string idempotencyKey);

    IReadOnlyList<PspResultSpoolEntry> List();

    void Remove(Guid merchantPublicId, string operation, string idempotencyKey);
}
