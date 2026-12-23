using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// <see cref="IPaymentRepository.GetAuthorizedBeforeAsync"/> 的游標位置：上一批最後一筆的
/// `(AuthorizedAt, Id)`，下一批從嚴格大於它的資料開始。
/// </summary>
public record AuthorizedCursor(DateTimeOffset AuthorizedAt, long Id);

/// <summary>
/// Payment 這個 Aggregate Root 的 repository——不是泛型 CRUD 介面，
/// 方法只服務 Payment 實際需要的操作。
/// 領域層只定義介面，實作分別在 PaymentSystem.Infrastructure（EF Core 正式版）
/// 與 PaymentSystem.Tests/TestKit（記憶體測試道具）。
/// </summary>
public interface IPaymentRepository
{
    Payment? GetById(long id);

    /// <summary>對外邊界用：依 <see cref="Payment.PublicId"/>（唯一索引）查，取得內部實體後內部一律走 long Id。</summary>
    Payment? GetByPublicId(Guid publicId);

    /// <summary>以 PSP 交易參考號查（它有唯一索引）。授權結果補寫與重送時，用來判斷這筆是否已經記過。</summary>
    Payment? GetByPspTransactionId(string pspTransactionId);

    void Save(Payment payment);

    /// <summary>
    /// 請款完成時間落在 [<paramref name="fromInclusive"/>, <paramref name="toExclusive"/>) 的
    /// 所有 Captured 付款（design/06-reconciliation.md）——對帳批次拿這批當「該出現在
    /// 某天 PSP 報表」的候選集合，比對報表逐筆核對。
    /// 2026-10-21（design/07-reconciliation-scale.md）：加 <paramref name="bucketNo"/>，只回該分桶
    /// （<see cref="Payment.PspBucket"/>）的付款，對帳批次一次處理一桶、不載入整天全部。
    /// </summary>
    Task<IReadOnlyList<Payment>> GetCapturedBetweenAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, int bucketNo);

    /// <summary>
    /// 仍是 <see cref="PaymentStatus.Authorized"/>、且 <see cref="Payment.AuthorizedAt"/> 早於
    /// <paramref name="cutoff"/> 的付款（2026-09-18，`Voided` 過期釋放排程用）。
    /// 2026-10-21 改成**游標分頁**（design/07-authorization-expiry-scale.md）：依 `(AuthorizedAt, Id)` 排序，
    /// 只回傳嚴格排在 <paramref name="after"/> 之後的前 <paramref name="take"/> 筆，×100 量級下不一次載入全部候選。
    /// 候選集合；是否真的能過期由呼叫端的狀態機決定。
    /// </summary>
    Task<IReadOnlyList<Payment>> GetAuthorizedBeforeAsync(DateTimeOffset cutoff, int take, AuthorizedCursor? after = null);

    /// <summary>
    /// 把 <paramref name="payment"/> 目前追蹤的內容**重新整理成資料庫現在的真實狀態**——
    /// 用在 <see cref="Payment.RowVersion"/> 樂觀並發衝突之後：這次的變更沒有一筆真的寫進去，
    /// 但需要知道「現在」是誰贏了、payment 現在真正是什麼狀態，才能決定怎麼回應
    /// （見 design/04-concurrent-capture-protection.md 的失敗模式表）。
    /// </summary>
    Task ReloadAsync(Payment payment);
}
